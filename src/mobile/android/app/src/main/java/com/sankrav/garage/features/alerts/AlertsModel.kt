package com.sankrav.garage.features.alerts

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.alerts.StaffAlertDto
import com.sankrav.garage.core.alerts.StaffAlertsDto
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.ErrorText
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import java.time.Instant

internal data class AlertsState(
    val epoch: Long? = null,
    val alerts: StaffAlertsDto? = null,
    val loading: Boolean = false,
    val failed: Boolean = false,
    val error: Int? = null,
    val retryAt: Instant? = null,
    val marking: Boolean = false,
    /** A tapped alert was not opened because the open job has unsaved changes. */
    val held: Boolean = false,
) {
    val unread get() = alerts?.unreadCount ?: 0
}

/**
 * Screen 15 and the unread badge. Refreshes on open, activation, foreground, pull and push hints. Without usable push
 * it polls every minute, and only while the app is in the foreground. Overlapping refreshes coalesce into one follow-up
 * read; a workspace change drops every reply that was still in flight.
 */
internal class AlertsModel(
    private val repository: AlertRepository,
    private val session: SessionCoordinator,
    private val pushReady: StateFlow<Boolean>,
    private val pollMs: Long = POLL_MS,
) : ViewModel() {
    var state by mutableStateOf(AlertsState())
        private set
    private var workspace: Workspace? = null
    private var refreshing: Job? = null
    private var again = false
    private var polling: Job? = null
    private var mark: Job? = null
    private var cooldown: Job? = null
    private var tapped: Job? = null

    fun reset() {
        tapped?.cancel()
        tapped = null
        refreshing?.cancel()
        polling?.cancel()
        mark?.cancel()
        cooldown?.cancel()
        refreshing = null
        polling = null
        cooldown = null
        again = false
        workspace = null
        state = AlertsState()
    }

    /** The app is in the foreground with [active]: read now, then poll while push cannot be relied on. */
    fun foreground(active: Workspace) {
        bind(active)
        refresh()
        polling?.cancel()
        polling =
            viewModelScope.launch {
                while (true) {
                    delay(pollMs)
                    if (!pushReady.value) refresh()
                }
            }
    }

    /** Leaving the foreground stops polling; nothing reads alerts in the background. */
    fun background() {
        polling?.cancel()
        polling = null
    }

    private fun bind(active: Workspace) {
        if (workspace?.epoch == active.epoch) return
        reset()
        workspace = active
        state = AlertsState(epoch = active.epoch)
    }

    /** The Alerts destination opened: read now, unless a read is already on its way. */
    fun opened() {
        if (refreshing?.isActive != true) refresh()
    }

    private fun current(active: Workspace) =
        workspace?.epoch == active.epoch && (session.state.value as? SessionState.Active)?.workspace?.epoch == active.epoch

    /** Starts a read, or asks the one in flight to read once more when it ends. */
    fun refresh() {
        val active = workspace ?: return
        if (coolingDown(state.retryAt)) return
        if (refreshing?.isActive == true) {
            again = true
            return
        }
        state = state.copy(loading = true)
        refreshing =
            viewModelScope.launch {
                do {
                    again = false
                    read(active)
                } while (again && current(active) && !coolingDown(state.retryAt))
                if (current(active)) state = state.copy(loading = false)
            }
    }

    /** One read. True only when the server answered for [active] and its list is now shown. */
    private suspend fun read(active: Workspace): Boolean =
        try {
            val alerts = repository.list(active)
            if (current(active)) state = state.copy(alerts = alerts, failed = false, error = null)
            current(active)
        } catch (failure: GarageFailure) {
            if (current(active)) failed(failure)
            false
        }

    private fun failed(failure: GarageFailure) {
        val api = failure as? ApiFailure
        val until = api?.retryAt?.takeIf { coolingDown(it) }
        state =
            state.copy(
                failed = state.alerts == null,
                error = ErrorText.forFailure(api?.code, api?.status, failure is NetworkFailure),
                retryAt = until ?: state.retryAt,
            )
        if (until != null) {
            cooldown?.cancel()
            cooldown =
                viewModelScope.launch {
                    waitFor(until.plusMillis(1))
                    state = state.copy(retryAt = null)
                }
        }
    }

    /** Marks [alert] read (when unread) and hands its job to [open]; the job screen verifies access itself. */
    fun open(
        alert: StaffAlertDto,
        open: (String) -> Unit,
    ) {
        val active = workspace ?: return
        state = state.copy(held = false)
        if (alert.unread) markOne(active, alert.id)
        open(alert.jobId)
    }

    /** The tapped alert stays in the list, unread, because opening its job now would discard unsaved changes. */
    fun hold() {
        if (workspace != null) state = state.copy(held = true)
    }

    /**
     * A notification tap for [active], which may arrive before the foreground read binds it. Reads the server list
     * first and hands [route] the alert only when that read succeeded and still lists it; null otherwise (a failed or
     * cooling-down read, or an alert this person can no longer see), so nothing is opened from a cached list.
     */
    fun openFromPush(
        active: Workspace,
        alertId: String,
        route: (StaffAlertDto?) -> Unit,
    ) {
        bind(active)
        // Only the latest tap routes: an earlier one still reading must not land after it.
        tapped?.cancel()
        tapped = null
        if (coolingDown(state.retryAt)) return route(null)
        tapped =
            viewModelScope.launch {
                val fresh = read(active)
                if (!current(active)) return@launch
                route(if (fresh) listed(alertId) else null)
            }
    }

    private fun listed(alertId: String): StaffAlertDto? {
        val alerts = state.alerts ?: return null
        return alerts.alerts.firstOrNull { it.id.equals(alertId, ignoreCase = true) }
    }

    private fun markOne(
        active: Workspace,
        id: String,
    ) {
        val alerts = state.alerts ?: return
        // Inside a server cooldown nothing is sent, so the alert honestly stays unread; it can be read again later.
        if (coolingDown(state.retryAt)) return
        // Shown as read at once; the next refresh corrects the count if the server disagrees.
        val wasUnread = alerts.alerts.any { it.id == id && it.unread }
        val next = alerts.alerts.map { if (it.id == id && it.unread) it.copy(readAt = Instant.now()) else it }
        // The server count covers alerts beyond this page, so it is decremented rather than recounted from the page.
        val unread = if (wasUnread) (alerts.unreadCount - 1).coerceAtLeast(0) else alerts.unreadCount
        state = state.copy(alerts = StaffAlertsDto(unread, next))
        viewModelScope.launch {
            try {
                repository.markRead(active, id)
            } catch (_: GarageFailure) {
                // Read state is advisory; the server copy wins on the next refresh.
            }
            if (current(active)) refresh()
        }
    }

    fun markAllRead() {
        val active = workspace ?: return
        if (state.marking || state.unread == 0 || coolingDown(state.retryAt)) return
        state = state.copy(marking = true, error = null)
        mark =
            viewModelScope.launch {
                try {
                    repository.markAllRead(active)
                } catch (failure: GarageFailure) {
                    if (current(active)) failed(failure)
                } finally {
                    if (current(active)) state = state.copy(marking = false)
                }
                if (current(active)) refresh()
            }
    }

    override fun onCleared() = reset()

    private companion object {
        const val POLL_MS = 60_000L
    }
}

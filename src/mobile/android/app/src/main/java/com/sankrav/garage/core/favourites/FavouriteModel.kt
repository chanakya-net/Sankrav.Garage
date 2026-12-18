package com.sankrav.garage.core.favourites

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.HTTP_CREATED
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.work.FavouriteDto
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.desk
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import java.time.Instant

internal data class FavouriteState(
    val visible: Boolean = false,
    val editing: ItemDraft? = null,
    val removing: FavouriteDto? = null,
    val items: List<FavouriteDto> = emptyList(),
    val busy: Boolean = false,
    val needsRefresh: Boolean = false,
    val readFailed: Boolean = false,
    val error: Int? = null,
    val notice: Int? = null,
    val retryAt: Instant? = null,
) {
    val listUnavailable get() = needsRefresh || readFailed
    val showRetry get() = editing == null && removing == null && (listUnavailable || error != null)

    /** A write in flight keeps its sheet; reads never block closing. */
    val dismissible get() = !busy || (editing == null && removing == null)
}

/**
 * Workshop data. Job revision, line permissions and the job's operation journal do not participate in these writes.
 * [onForbidden] runs after a 403, so the owning screen can drop controls the person's role no longer allows.
 */
internal class FavouriteModel(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val scope: CoroutineScope,
    private val onForbidden: () -> Unit = {},
) {
    var state by mutableStateOf(FavouriteState())
        private set
    val items get() = state.items
    private var workspace: Workspace? = null
    private var task: Job? = null

    fun reset() {
        task?.cancel()
        workspace = null
        state = FavouriteState()
    }

    fun bind(active: Workspace) {
        if (workspace?.epoch == active.epoch) return
        reset()
        workspace = active
    }

    /** [read] false opens inside a caller's Retry-After: the list shows as unread and Retry reads it after the wait. */
    fun open(read: Boolean = true) {
        if (workspace?.role?.desk != true) return
        state = state.copy(visible = true, notice = null)
        if (read) reload() else state = state.copy(readFailed = true)
    }

    fun reload() {
        runTask { ws ->
            readList(ws)
        }
    }

    private suspend fun readList(ws: Workspace) {
        val list =
            try {
                session.read(ws.epoch) { api.get<List<FavouriteDto>>("favourites", it) }
            } catch (failure: GarageFailure) {
                if (current(ws)) state = state.copy(readFailed = true)
                throw failure
            }
        if (current(ws)) {
            val message = if (state.needsRefresh) R.string.intake_unconfirmed_save else null
            state = state.copy(items = list, needsRefresh = false, readFailed = false, error = message)
        }
    }

    fun dismiss() {
        if (!state.dismissible) return
        val back = state.editing != null || state.removing != null
        // Reopening during Retry-After cannot start a read. Keep the retry affordance for the failed list.
        val error = state.error.takeIf { state.listUnavailable || coolingDown(state.retryAt) }
        state = state.copy(visible = back, editing = null, removing = null, error = error, notice = null)
    }

    fun edit(item: ItemDraft) {
        if (!state.visible || state.listUnavailable || state.busy || coolingDown(state.retryAt)) return
        state = state.copy(editing = item, notice = null, error = null)
    }

    fun confirmRemoval(item: FavouriteDto) {
        if (!state.visible || state.listUnavailable || state.busy || coolingDown(state.retryAt) || item !in items) return
        state = state.copy(removing = item, notice = null, error = null)
    }

    fun save() {
        val draft = state.editing ?: return
        if (!draft.valid(favourite = true, showPrice = true) || workspace?.role?.desk != true) return
        val id = draft.favouriteId
        if (id != null && items.none { it.id == id }) return
        write { ws ->
            val result =
                session.write(ws.epoch) { token ->
                    val body = draft.payload(null, true, emptyList())
                    if (id == null) {
                        api.send<FavouriteDto>(Verb.Post, "favourites", token, body)
                    } else {
                        api.send<FavouriteDto>(Verb.Put, "favourites/$id", token, body)
                    }
                }
            val item = result.value
            val expected = if (id == null) HTTP_CREATED else HTTP_OK
            if (result.status != expected || item.id.isBlank() || (id != null && item.id != id)) throw ProtocolFailure()
            if (current(ws)) {
                val updated = items.filterNot { it.id == item.id } + item
                state = state.copy(editing = null, items = updated.sortedBy { it.description }, notice = R.string.work_favourite_saved)
            }
        }
    }

    fun remove() {
        val item = state.removing ?: return
        if (workspace?.role?.desk != true) return
        write { ws ->
            session.write(ws.epoch) { api.sendNoContent(Verb.Delete, "favourites/${item.id}", it, null) }
            if (current(ws)) state = state.copy(removing = null, items = items - item, notice = R.string.work_favourite_removed)
        }
    }

    /** An uncertain, unkeyed write must be checked against the workshop list before another edit. */
    private fun write(block: suspend (Workspace) -> Unit) {
        if (state.listUnavailable) return
        runTask { ws ->
            try {
                block(ws)
            } catch (failure: GarageFailure) {
                if (!current(ws)) return@runTask
                val apiFailure = failure as? ApiFailure
                val uncertain = apiFailure == null || apiFailure.status >= 500 || apiFailure.status in setOf(408, 425)
                if (!uncertain || apiFailure?.code == "RateLimit.Unavailable") throw failure
                state = state.copy(editing = null, removing = null, needsRefresh = true)
                if (coolingDown(apiFailure?.retryAt)) throw failure
                readList(ws)
            }
        }
    }

    private fun current(ws: Workspace) = workspace === ws && (session.state.value as? SessionState.Active)?.workspace?.epoch == ws.epoch

    private fun runTask(block: suspend (Workspace) -> Unit) {
        val ws = workspace ?: return
        if (state.busy || coolingDown(state.retryAt) || !current(ws)) return
        state = state.copy(busy = true, error = null, retryAt = null, notice = null)
        task =
            scope.launch {
                try {
                    block(ws)
                } catch (failure: GarageFailure) {
                    if (current(ws)) {
                        val error = failure as? ApiFailure
                        val message = ErrorText.forFailure(error?.code, error?.status, failure is NetworkFailure)
                        state = state.copy(error = message, retryAt = error?.retryAt)
                        if (error?.status == FORBIDDEN) onForbidden()
                    }
                } finally {
                    if (current(ws)) state = state.copy(busy = false)
                }
            }
    }

    private companion object {
        const val FORBIDDEN = 403
    }
}

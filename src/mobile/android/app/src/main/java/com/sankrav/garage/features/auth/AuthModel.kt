package com.sankrav.garage.features.auth

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.OwnerAction
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.ErrorText
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.Instant

internal data class AuthUiState(
    val busy: Boolean = true,
    val shared: Boolean = false,
    val message: Int? = null,
    val retryAt: Instant? = null,
)

/** Browser launches are consumed once by a resumed activity. A fold only changes the layout. */
internal class AuthModel(
    private val auth: AuthRepository,
) : ViewModel() {
    private val mutable = MutableStateFlow(AuthUiState())
    val state = mutable.asStateFlow()
    val pendingLogout = auth.pendingLogout
    val paused = auth.paused
    private val launches = Channel<String>(capacity = 1)
    val browser = launches.receiveAsFlow()
    private var completing = false
    private var launchingOwner = false

    init {
        viewModelScope.launch {
            try {
                val shared = auth.shared()
                mutable.update { it.copy(shared = shared) }
            } catch (_: GarageFailure) {
                mutable.update { it.copy(message = R.string.auth_session_not_saved) }
            } finally {
                if (!completing) mutable.update { it.copy(busy = false) }
            }
        }
    }

    suspend fun portal() = auth.portal()

    suspend fun resume() = auth.resume()

    fun setShared(value: Boolean) {
        if (state.value.busy) return
        runTask {
            try {
                auth.shared(value)
            } finally {
                val current = auth.shared()
                mutable.update { it.copy(shared = current) }
            }
        }
    }

    fun start(forceFresh: Boolean = false) {
        if (state.value.busy || state.value.retryAt?.isAfter(Instant.now()) == true) return
        runTask {
            val url = auth.start(forceFresh)
            mutable.update { it.copy(message = null) }
            launches.send(url)
        }
    }

    suspend fun verifyOwner(action: OwnerAction) {
        if (launchingOwner) return
        launchingOwner = true
        var queued = false
        try {
            val url = auth.beginOwner(action)
            mutable.update { it.copy(message = null, retryAt = null) }
            launches.send(url)
            queued = true
        } finally {
            if (!queued) launchingOwner = false
        }
    }

    /** App-scoped verification survives the tab. Only the short launch interval suppresses duplicate taps. */
    fun tabOpened() {
        launchingOwner = false
    }

    fun clearMessage() = mutable.update { it.copy(message = null) }

    fun receive(link: String?) {
        val code = auth.code(link) ?: return
        if (completing) return
        launchingOwner = false
        completing = true
        runTask {
            try {
                val outcome = auth.complete(code, ::verifyOwner) ?: return@runTask
                mutable.update { it.copy(message = message(outcome), retryAt = null) }
            } finally {
                completing = false
            }
        }
    }

    fun cancel(failed: Boolean = false) {
        if (completing) return
        launchingOwner = false
        runTask {
            val result = auth.cancel()
            val message = if (failed) R.string.sso_unavailable else result?.let(::message)
            mutable.update { it.copy(message = message) }
        }
    }

    fun reset(signedOut: Boolean) {
        if (signedOut) {
            launchingOwner = false
            mutable.update { it.copy(message = null, retryAt = null) }
        }
    }

    private fun runTask(action: suspend () -> Unit) {
        mutable.update { it.copy(busy = true) }
        viewModelScope.launch {
            try {
                action()
            } catch (failure: ApiFailure) {
                val message =
                    when (failure.status) {
                        BAD_REQUEST -> R.string.sso_restart
                        UNAVAILABLE -> R.string.sso_unavailable
                        else -> ErrorText.forFailure(failure.code, failure.status)
                    }
                mutable.update { it.copy(message = message, retryAt = failure.retryAt) }
            } catch (_: StorageFailure) {
                mutable.update { it.copy(message = R.string.auth_session_not_saved) }
            } catch (_: StaleScope) {
                mutable.update { it.copy(message = R.string.sso_restart) }
            } catch (_: GarageFailure) {
                mutable.update { it.copy(message = R.string.sso_unavailable) }
            } finally {
                mutable.update { it.copy(busy = false) }
            }
        }
    }

    private fun message(outcome: String): Int? =
        when (outcome) {
            "signed-in" -> null
            "email-needed" -> R.string.sso_email
            "access-denied" -> R.string.sso_denied
            "second-factor-needed" -> R.string.sso_second
            "owner-retry" -> R.string.sso_owner_retry
            "switch-cancelled" -> R.string.sso_switch_cancelled
            "unavailable" -> R.string.sso_unavailable
            else -> R.string.sso_restart
        }

    private companion object {
        const val BAD_REQUEST = 400
        const val UNAVAILABLE = 503
    }
}

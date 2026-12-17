package com.sankrav.garage

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.theme.Appearance
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.Clock

/** Saved appearance; implemented over SharedPreferences in the app and by fakes in tests. */
internal interface AppearancePort {
    suspend fun load(): Appearance

    suspend fun save(appearance: Appearance)
}

/** What the shell drives in feature models without depending on their internals. */
internal interface ShellHooks {
    /**
     * The account, workshop, membership or role changed: every feature drops the previous workspace. [signedOut] is
     * true when a signed-in session ended (explicit sign-out or expiry), so per-person state such as a pending
     * invitation goes too.
     */
    fun resetWorkspace(signedOut: Boolean)

    /** Opens a job in the job book, such as one a finished intake created. */
    fun openJob(jobId: String)
}

/**
 * The root state owner above the adaptive layout. Renders [SessionState], owns the shell destination, the intake
 * task, sign-out and lock recovery, and resets every feature whenever the workspace epoch changes. Configuration
 * changes keep this model, so nothing here reloads or submits on fold, rotation or locale change.
 */
internal class GarageModel(
    private val session: SessionCoordinator,
    private val settings: AppearancePort,
    private val hooks: ShellHooks,
    private val startServices: suspend () -> Unit,
    private val network: Flow<Boolean> = flowOf(true),
    private val clock: Clock = Clock.systemUTC(),
) : ViewModel() {
    private val mutable = MutableStateFlow(GarageState())
    val state: StateFlow<GarageState> = mutable.asStateFlow()
    private var started = false
    private var scope: Long? = null
    private var notices = 0L

    fun start() {
        if (started) return
        started = true
        viewModelScope.launch { mutable.update { it.copy(appearance = settings.load()) } }
        viewModelScope.launch { session.state.collect(::onSession) }
        viewModelScope.launch { network.collect { online -> mutable.update { it.copy(offline = !online) } } }
        viewModelScope.launch { startServices() }
    }

    fun dispatch(action: ShellAction) {
        when (action) {
            ShellAction.OpenPreferences -> mutable.update { it.copy(preferences = true) }
            ShellAction.ClosePreferences -> mutable.update { it.copy(preferences = false) }
            is ShellAction.Navigate -> navigate(action.destination)
            ShellAction.NewJob -> mutable.update { if (it.workspace?.role in DESK_ROLES) it.copy(intake = true) else it }
            ShellAction.CloseIntake -> mutable.update { it.copy(intake = false) }
            is ShellAction.IntakeDone -> intakeDone(action)
            ShellAction.OpenSwitcher -> mutable.update { if (it.workspace != null) it.copy(switcher = true) else it }
            ShellAction.CloseSwitcher -> mutable.update { it.copy(switcher = false) }
            ShellAction.SignOut -> requestSignOut()
            ShellAction.ConfirmSignOut -> confirmSignOut()
            ShellAction.DismissSignOut -> mutable.update { it.copy(signOut = null) }
            ShellAction.Retry -> retry()
            is ShellAction.NoticeShown -> mutable.update { if (it.notice?.id == action.id) it.copy(notice = null) else it }
            ShellAction.CaptureHandled -> mutable.update { it.copy(capture = null) }
            ShellAction.Back -> back()
            is ShellAction.UpdateAppearance -> updateAppearance(action)
        }
    }

    private fun onSession(next: SessionState) {
        val epoch = epochOf(next)
        val changed = epoch != scope
        val ended = scope != null && endsSession(next)
        scope = epoch
        if (changed) hooks.resetWorkspace(signedOut = ended)
        mutable.update { current ->
            if (!changed) {
                current.copy(session = next)
            } else {
                current.copy(
                    session = next,
                    destination = Destination.start,
                    intake = false,
                    switcher = false,
                    signOut = null,
                    capture = current.capture?.takeIf { it.epoch == epoch },
                    retrying = false,
                )
            }
        }
    }

    private fun navigate(destination: Destination) {
        mutable.update { state ->
            val workspace = state.workspace ?: return@update state
            if (destination.visibleTo(workspace.role)) state.copy(destination = destination) else state
        }
    }

    private fun intakeDone(action: ShellAction.IntakeDone) {
        val state = mutable.value
        val workspace = state.workspace ?: return
        if (!state.intake) return
        hooks.openJob(action.finished.jobId)
        val capture = if (action.finished.guidedCapture) GuidedCapture(action.finished.jobId, workspace.epoch) else null
        mutable.update {
            it.copy(
                intake = false,
                destination = Destination.Jobs,
                notice = ShellNotice(++notices, TextValue.Resource(R.string.shell_job_opened)),
                capture = capture ?: it.capture,
            )
        }
    }

    private fun requestSignOut() {
        val state = mutable.value
        if (state.signOut != null || epochOf(state.session) == null) return
        mutable.update { it.copy(signOut = SignOutPrompt.Counting, switcher = false) }
        viewModelScope.launch {
            val work: PendingWork? =
                try {
                    session.pendingWork()
                } catch (_: StorageFailure) {
                    // Counts are unknown; the dialog still warns that drafts are deleted.
                    null
                }
            mutable.update { if (it.signOut == SignOutPrompt.Counting) it.copy(signOut = SignOutPrompt.Ready(work)) else it }
        }
    }

    /** Clears every feature at once, before any I/O, then signs out. Sign In shows without waiting for the network. */
    private fun confirmSignOut() {
        if (mutable.value.signOut !is SignOutPrompt.Ready) return
        // Invalidate the epoch synchronously, before cancellation callbacks can finish capture or send.
        viewModelScope.launch(start = CoroutineStart.UNDISPATCHED) {
            session.signOut { onSession(session.state.value) }
        }
    }

    private fun retry() {
        val state = mutable.value
        val locked = state.session as? SessionState.Locked ?: return
        val retryable = locked.reason == LockReason.LogoutIncomplete || locked.reason == LockReason.Unavailable
        if (!retryable || state.retrying || locked.retryAt?.isAfter(clock.instant()) == true) return
        mutable.update { it.copy(retrying = true) }
        viewModelScope.launch {
            session.retry()
            mutable.update { it.copy(retrying = false) }
        }
    }

    private fun back() {
        mutable.update { state ->
            when {
                state.signOut != null -> state.copy(signOut = null)
                state.switcher -> state.copy(switcher = false)
                state.preferences -> state.copy(preferences = false)
                state.intake -> state.copy(intake = false)
                state.workspace != null && state.destination != Destination.start -> state.copy(destination = Destination.start)
                else -> state
            }
        }
    }

    private fun updateAppearance(action: ShellAction.UpdateAppearance) {
        mutable.update { it.copy(appearance = action.appearance) }
        viewModelScope.launch { settings.save(action.appearance) }
    }

    private companion object {
        /** Roles that may open a job (SPEC 3.1); the server enforces the same rule. */
        val DESK_ROLES = setOf(WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser)

        /** A signed-in session is ending: explicit sign-out (locked while cleaning up) or expiry. Never a switch. */
        fun endsSession(state: SessionState): Boolean =
            state is SessionState.SignedOut ||
                (state is SessionState.Locked && state.reason in setOf(LockReason.SigningOut, LockReason.LogoutIncomplete))

        /** The workspace a state belongs to; null when no account is in scope. */
        fun epochOf(state: SessionState): Long? =
            when (state) {
                is SessionState.Active -> state.workspace.epoch
                is SessionState.NeedsWorkshopSetup -> state.epoch
                is SessionState.NeedsWorkshopSelection -> state.epoch
                SessionState.Restoring, is SessionState.SignedOut, is SessionState.Locked -> null
            }
    }
}

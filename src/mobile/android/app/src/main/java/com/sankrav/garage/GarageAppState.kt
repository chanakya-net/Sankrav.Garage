package com.sankrav.garage

import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeFinished
import com.sankrav.garage.theme.Appearance

/**
 * Top-level destinations of the app shell, in navigation order. Add a destination here, with the roles that may see
 * it, when its stage lands (Alerts for everyone, Staff for owners); the bar, the rail and back handling follow.
 */
internal enum class Destination(
    @param:StringRes val label: Int,
    @param:DrawableRes val icon: Int,
) {
    Jobs(R.string.nav_jobs, R.drawable.ic_job_book),
    Alerts(R.string.nav_alerts, R.drawable.ic_notifications),
    Staff(R.string.nav_staff, R.drawable.ic_group),
    Settings(R.string.nav_settings, R.drawable.preferences),
    ;

    fun visibleTo(role: WorkshopRole): Boolean =
        when (this) {
            Jobs, Alerts, Settings -> role != WorkshopRole.Unknown
            Staff -> role == WorkshopRole.Owner
        }

    companion object {
        val start = Jobs

        fun visibleTo(role: WorkshopRole) = entries.filter { it.visibleTo(role) }
    }
}

/** Sign-out confirmation: counting local work first, then the counts the person confirms against. */
internal sealed interface SignOutPrompt {
    data object Counting : SignOutPrompt

    data class Ready(
        val work: PendingWork?,
    ) : SignOutPrompt
}

/** A transient confirmation for the snackbar. [id] makes repeated identical messages distinct. */
internal data class ShellNotice(
    val id: Long,
    val text: TextValue,
)

/**
 * Raised once per confirmed intake that asked for guided capture. Stage 2 opens the camera for [jobId] and then
 * dispatches [ShellAction.CaptureHandled]; it is dropped when the workspace changes.
 */
internal data class GuidedCapture(
    val jobId: String,
    val epoch: Long,
)

internal sealed interface ShellAction {
    data object OpenPreferences : ShellAction

    data object ClosePreferences : ShellAction

    data class Navigate(
        val destination: Destination,
    ) : ShellAction

    data object NewJob : ShellAction

    data object CloseIntake : ShellAction

    data class IntakeDone(
        val finished: IntakeFinished,
    ) : ShellAction

    data object OpenSwitcher : ShellAction

    data object CloseSwitcher : ShellAction

    data object SignOut : ShellAction

    data object ConfirmSignOut : ShellAction

    data object DismissSignOut : ShellAction

    data object Retry : ShellAction

    data class NoticeShown(
        val id: Long,
    ) : ShellAction

    data object CaptureHandled : ShellAction

    data object Back : ShellAction

    data class UpdateAppearance(
        val appearance: Appearance,
    ) : ShellAction
}

/** Everything the root renders. Only an active session shows workshop data. */
internal data class GarageState(
    val appearance: Appearance? = null,
    val session: SessionState = SessionState.Restoring,
    val destination: Destination = Destination.start,
    val preferences: Boolean = false,
    val intake: Boolean = false,
    val switcher: Boolean = false,
    val signOut: SignOutPrompt? = null,
    val notice: ShellNotice? = null,
    val capture: GuidedCapture? = null,
    val retrying: Boolean = false,
    val offline: Boolean = false,
) {
    val workspace: Workspace?
        get() = (session as? SessionState.Active)?.workspace

    val ready: Boolean
        get() = appearance != null && session != SessionState.Restoring

    val canGoBack: Boolean
        get() = signOut != null || switcher || preferences || intake || (workspace != null && destination != Destination.start)
}

package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.db.MemberScope
import kotlinx.coroutines.CancellationException
import java.time.Instant

internal data class Account(
    val user: StaffUser,
    val workshops: List<WorkshopSummary>,
)

/** The verified active membership. [epoch] changes whenever account, workshop, membership or role changes. */
internal data class Workspace(
    val account: Account,
    val workshop: WorkshopSummary,
    val epoch: Long,
) {
    val user: StaffUser
        get() = account.user

    val memberId: String
        get() = workshop.memberId

    val role: WorkshopRole
        get() = workshop.role

    val scope: MemberScope
        get() = MemberScope(account.user.id, workshop.workshopId, workshop.memberId)
}

internal enum class SignedOutReason {
    /** First launch, explicit sign-out or no remembered session. */
    None,

    /** The server rejected the refresh token or it expired. */
    Expired,

    /** A rotation reply was lost or unverifiable, or a pending marker was found. Sign in again. */
    Uncertain,

    /** Switching to the chosen workshop was denied or could not be confirmed. */
    SwitchDenied,

    /** A remembered session's new credential could not be stored securely on this phone, so it was not used. */
    NotSaved,
}

internal enum class LockReason {
    Switching,
    SigningOut,

    /** Local sign-out cleanup failed. Nothing unlocks until [SessionCoordinator.retry] succeeds. */
    LogoutIncomplete,

    /** Restore could not reach the server without consuming the credential. Retry after [SessionState.Locked.retryAt]. */
    Unavailable,
}

/** What the root shell renders. Only [Active] may show workshop data. */
internal sealed interface SessionState {
    data object Restoring : SessionState

    data class SignedOut(
        val reason: SignedOutReason = SignedOutReason.None,
    ) : SessionState

    data class NeedsWorkshopSetup(
        val account: Account,
        val epoch: Long,
    ) : SessionState

    data class NeedsWorkshopSelection(
        val account: Account,
        val epoch: Long,
    ) : SessionState

    data class Active(
        val workspace: Workspace,
    ) : SessionState

    data class Locked(
        val reason: LockReason,
        val retryAt: Instant? = null,
    ) : SessionState
}

/** Counts of local work that sign-out affects across every workshop of the outgoing account. */
internal data class PendingWork(
    val drafts: Int = 0,
    val unresolvedOperations: Int = 0,
    val queued: Int = 0,
    val failed: Int = 0,
    val blocked: Int = 0,
    val preparing: Int = 0,
    val uploading: Int = 0,
    val unresolvedWork: Int = 0,
) {
    operator fun plus(other: PendingWork) =
        PendingWork(
            drafts + other.drafts,
            unresolvedOperations + other.unresolvedOperations,
            queued + other.queued,
            failed + other.failed,
            blocked + other.blocked,
            preparing + other.preparing,
            uploading + other.uploading,
            unresolvedWork + other.unresolvedWork,
        )
}

/**
 * Local stores and services that must follow the session: drafts now; outbox, PDF cache and push later.
 * Implementations must be idempotent and throw StorageFailure when durable cleanup fails.
 */
internal interface SessionParticipant {
    suspend fun pendingWork(userId: String): PendingWork = PendingWork()

    /** Before admitting a signed-out person to a shared device, finish purging prior work. */
    suspend fun prepareSharedLogin() = Unit

    /** Removes data that must not survive sign-out, across every workshop of [userId]. */
    suspend fun clearAccount(userId: String) = Unit

    /** The workspace ended (switch, role change or sign-out): drop its in-memory views, grants and notifications. */
    suspend fun leaveWorkspace(workspace: Workspace) = Unit

    /** Best-effort remote cleanup with the outgoing bearer, run before the session is revoked. */
    suspend fun revokeRemote(bearer: String) = Unit

    /** As [revokeRemote] with the bearer, for participants that must also know whose session [outgoing] was. */
    suspend fun revokeRemote(outgoing: Credentials) = revokeRemote(outgoing.access)
}

/** No usable session remains. The shell already shows Sign In. */
internal class SessionEnded : GarageFailure("Session ended")

/** The workspace changed while the call ran. Its result is dropped and must never reach the new workspace. */
internal class StaleScope : CancellationException("Workspace changed")

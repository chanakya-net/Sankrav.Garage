package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.api.WorkshopSummary
import java.time.Instant

/** The live credential pair and scope. Held only in memory; never logged. */
internal data class Credentials(
    val access: String,
    val accessExpiresAt: Instant,
    val refresh: String,
    val refreshExpiresAt: Instant,
    val sessionId: String,
    val user: StaffUser,
    val active: WorkshopSummary?,
    val workshops: List<WorkshopSummary>,
    val remember: Boolean,
    val generation: Long,
    val signOutToken: String? = null,
    val familyId: String? = null,
    val ownerVerified: Boolean = false,
) {
    override fun toString() = "Credentials"

    companion object {
        fun from(
            response: AuthSessionResponse,
            remember: Boolean,
            generation: Long,
        ) = Credentials(
            response.accessToken,
            response.expiresAt,
            response.refreshToken,
            response.refreshTokenExpiresAt,
            response.sessionId,
            response.user,
            response.activeWorkshop,
            response.workshops,
            remember,
            generation,
            response.signOutToken,
            response.familyId,
            response.ownerVerified,
        )
    }
}

/** What a session response must prove before it may authorize anything. */
internal object SessionRules {
    /** A freshly issued session: usable tokens and an active workshop that is one of the listed memberships. */
    fun isUsable(
        response: AuthSessionResponse,
        now: Instant,
    ): Boolean =
        response.accessToken.isNotBlank() &&
            response.refreshToken.isNotBlank() &&
            response.sessionId.isNotBlank() &&
            response.user.id.isNotBlank() &&
            response.expiresAt.isAfter(now) &&
            response.refreshTokenExpiresAt.isAfter(now) &&
            response.activeWorkshop.let { active -> active == null || active in response.workshops }

    /**
     * A rotation successor: same person, replaced token, new session row, and the expected workshop with the same
     * membership. A plain refresh keeps the workshop; a switch must land on [target]. Role may change.
     */
    fun isSuccessor(
        previous: Credentials,
        response: AuthSessionResponse,
        target: String?,
        now: Instant,
    ): Boolean {
        if (!isUsable(response, now)) return false
        if (response.user.id != previous.user.id || response.refreshToken == previous.refresh) return false
        if (previous.familyId != null && response.familyId != previous.familyId) return false
        if (response.sessionId == previous.sessionId) return false
        val active = response.activeWorkshop
        if (target != null) return active?.workshopId == target
        val before = previous.active ?: return active == null
        return active?.workshopId == before.workshopId && active.memberId == before.memberId
    }
}

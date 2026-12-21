package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable(with = WorkshopRoleSerializer::class)
internal enum class WorkshopRole {
    Owner,
    Manager,
    Adviser,
    Mechanic,
    Unknown,
}

internal object WorkshopRoleSerializer :
    TolerantEnumSerializer<WorkshopRole>("WorkshopRole", WorkshopRole.entries, WorkshopRole.Unknown)

@Serializable
internal data class StaffUser(
    val id: String,
    val displayName: String,
    val email: String? = null,
    val phone: String? = null,
    val emailVerified: Boolean = false,
)

@Serializable
internal data class WorkshopSummary(
    val workshopId: String,
    val name: String,
    val role: WorkshopRole,
    val memberId: String,
    val timeZone: String? = null,
)

/** Credentials and scope from sign-in, workshop creation and refresh. Never log it. */
@Serializable
internal data class AuthSessionResponse(
    val accessToken: String,
    val refreshToken: String,
    @Serializable(with = InstantSerializer::class)
    val expiresAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val refreshTokenExpiresAt: Instant,
    val sessionId: String,
    val user: StaffUser,
    val activeWorkshop: WorkshopSummary? = null,
    val workshops: List<WorkshopSummary> = emptyList(),
    val signOutToken: String? = null,
    val familyId: String? = null,
    val ownerVerified: Boolean = false,
) {
    override fun toString() = "AuthSessionResponse"
}

@Serializable
internal data class CurrentStaffResponse(
    val user: StaffUser,
    val activeWorkshop: WorkshopSummary? = null,
    val workshops: List<WorkshopSummary> = emptyList(),
)

@Serializable
internal class RefreshRequest(
    val refreshToken: String,
    val workshopId: String? = null,
)

@Serializable
internal class SignOutRequest(
    val refreshToken: String? = null,
    val signOutToken: String? = null,
)

@Serializable
internal class AccountBootstrap(
    val accountPortal: String,
)

@Serializable
internal class AppStart(
    val challenge: String,
    val installationId: String,
    val forceFresh: Boolean,
    val sharedDevice: Boolean,
    val requireMfa: Boolean = false,
    val channel: String = "android",
)

@Serializable
internal class AppStarted(
    val attempt: String,
    val signInUrl: String,
    @Serializable(with = InstantSerializer::class)
    val expiresAt: Instant,
    val accountPortal: String,
)

@Serializable
internal class AppComplete(
    val attempt: String,
    val returnCode: String,
    val verifier: String,
    val installationId: String,
)

@Serializable
internal class AppCompleted(
    val outcome: String,
    val userId: String? = null,
    val session: AuthSessionResponse? = null,
)

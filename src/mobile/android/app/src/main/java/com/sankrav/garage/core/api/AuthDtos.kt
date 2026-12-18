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

/** Credentials and scope from sign-in, verification, invitation, workshop creation and refresh. Never log it. */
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
internal class SignInRequest(
    val email: String,
    val password: String,
    val workshopId: String? = null,
)

@Serializable
internal class RegisterRequest(
    val displayName: String,
    val email: String,
    val phone: String? = null,
)

@Serializable
internal class VerifyEmailRequest(
    val email: String,
    val code: String,
    val password: String,
)

@Serializable
internal class EmailOnlyRequest(
    val email: String,
)

@Serializable
internal class ConfirmPasswordResetRequest(
    val email: String,
    val code: String,
    val newPassword: String,
)

@Serializable
internal class RefreshRequest(
    val refreshToken: String,
    val workshopId: String? = null,
)

@Serializable
internal class SignOutRequest(
    val refreshToken: String? = null,
)

@Serializable
internal class AcceptInvitationRequest(
    val token: String,
    val displayName: String? = null,
    val password: String? = null,
)

package com.sankrav.garage.core.staff

import com.sankrav.garage.core.api.InstantSerializer
import com.sankrav.garage.core.api.TolerantEnumSerializer
import com.sankrav.garage.core.api.WorkshopRole
import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable(with = MembershipStatusSerializer::class)
internal enum class MembershipStatus {
    Active,
    Removed,
    Unknown,
}

internal object MembershipStatusSerializer :
    TolerantEnumSerializer<MembershipStatus>("MembershipStatus", MembershipStatus.entries, MembershipStatus.Unknown)

/** A team member. Contact details are personal data: never logged, shown only to the Owner. */
@Serializable
internal data class WorkshopMemberDto(
    val memberId: String,
    val staffUserId: String,
    val displayName: String,
    val email: String? = null,
    val phone: String? = null,
    val role: WorkshopRole,
    val status: MembershipStatus,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val removedAt: Instant? = null,
) {
    override fun toString() = "WorkshopMemberDto(memberId=$memberId, role=$role, status=$status)"
}

@Serializable
internal data class StaffInvitationDto(
    val id: String,
    val workshopId: String,
    val maskedEmail: String?,
    val deliveryState: String,
    val role: WorkshopRole,
    @Serializable(with = InstantSerializer::class)
    val expiresAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val acceptedAt: Instant? = null,
    @Serializable(with = InstantSerializer::class)
    val revokedAt: Instant? = null,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
) {
    fun pending(now: Instant) = acceptedAt == null && revokedAt == null && expiresAt.isAfter(now)

    override fun toString() = "StaffInvitationDto(id=$id, role=$role)"
}

@Serializable
internal class InviteRequest(
    val email: String,
    val role: WorkshopRole,
) {
    override fun toString() = "InviteRequest(role=$role)"
}

@Serializable
internal class RoleRequest(
    val role: WorkshopRole,
)

/** PATCH workshops/{id} replaces the whole profile, so every field travels back unchanged except the edited one. */
@Serializable
internal data class WorkshopUpdateRequest(
    val name: String,
    val phone: String,
    val address: String,
    val timeZone: String,
    val documentLanguage: String,
    val jobAgeingDays: Int,
)

@Serializable
internal data class WorkSettingsDto(
    val approvalLinkDays: Int,
    val hidePricesFromMechanics: Boolean,
)

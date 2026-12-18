package com.sankrav.garage.features.staff

import com.sankrav.garage.core.api.WorkshopDto
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentSettingsDto
import com.sankrav.garage.core.staff.MembershipStatus
import com.sankrav.garage.core.staff.StaffInvitationDto
import com.sankrav.garage.core.staff.WorkSettingsDto
import com.sankrav.garage.core.staff.WorkshopMemberDto
import java.time.Instant

/** Form text stays as typed until saved, so a failed save never loses the owner's edit. */
internal data class StaffForms(
    val inviteEmail: String = "",
    val inviteRole: WorkshopRole = WorkshopRole.Mechanic,
    val ageing: String = "",
    val linkDays: String = "",
    val deleteDefault: Boolean = false,
    val deleteDays: String = "",
    val approvalDays: String = "",
    val hidePrices: Boolean = false,
) {
    val inviteValid get() = DocumentRules.validEmail(inviteEmail)
    val ageingValid get() = ageing.trim().toIntOrNull() in AGEING_DAYS
    val documentsValid
        get() = DocumentRules.validDays(linkDays.trim().toIntOrNull()) && DocumentRules.validDays(deleteDays.trim().toIntOrNull())
    val workValid get() = approvalDays.trim().toIntOrNull() in APPROVAL_DAYS

    /** Compared as numbers, so "012" against a saved 12 is no change. */
    fun ageingChanged(profile: WorkshopDto?) = ageing.trim().toIntOrNull() != profile?.jobAgeingDays

    fun documentSettings() = DocumentSettingsDto(linkDays.trim().toInt(), deleteDefault, deleteDays.trim().toInt())

    fun workSettings() = WorkSettingsDto(approvalDays.trim().toInt(), hidePrices)

    fun documentsChanged(saved: DocumentSettingsDto?) = documentsValid && documentSettings() != saved

    fun workChanged(saved: WorkSettingsDto?) = workValid && workSettings() != saved

    override fun toString() = "StaffForms(redacted)"

    companion object {
        val AGEING_DAYS = 1..365
        val APPROVAL_DAYS = 1..14
        val ROLES = listOf(WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser, WorkshopRole.Mechanic)
    }
}

internal enum class StaffSection { Team, Ageing, Documents, Work, Favourites }

internal data class StaffState(
    val epoch: Long? = null,
    val members: List<WorkshopMemberDto>? = null,
    val invitations: List<StaffInvitationDto> = emptyList(),
    val profile: WorkshopDto? = null,
    val documents: DocumentSettingsDto? = null,
    val work: WorkSettingsDto? = null,
    val forms: StaffForms = StaffForms(),
    val section: StaffSection = StaffSection.Team,
    /** On a phone the hub lists the sections; true once the owner has drilled into [section]. */
    val open: Boolean = false,
    val loading: Boolean = false,
    val loadFailed: Boolean = false,
    val busy: Boolean = false,
    val error: Int? = null,
    val notice: Int? = null,
    val retryAt: Instant? = null,
    val removing: WorkshopMemberDto? = null,
    val inviteUnconfirmed: Boolean = false,
) {
    val active get() = members.orEmpty().filter { it.status == MembershipStatus.Active }
    val removed get() = members.orEmpty().filter { it.status == MembershipStatus.Removed }

    fun pendingInvitations(now: Instant) = invitations.filter { it.pending(now) }.sortedByDescending { it.createdAt }

    /** The last active Owner can neither leave the Owner role nor be removed; the server enforces the same rule. */
    fun lastOwner(member: WorkshopMemberDto) = member.role == WorkshopRole.Owner && active.count { it.role == WorkshopRole.Owner } <= 1
}

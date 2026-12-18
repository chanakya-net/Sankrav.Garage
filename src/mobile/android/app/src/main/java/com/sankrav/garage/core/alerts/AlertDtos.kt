package com.sankrav.garage.core.alerts

import com.sankrav.garage.core.api.InstantSerializer
import com.sankrav.garage.core.api.TolerantEnumSerializer
import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable(with = StaffAlertKindSerializer::class)
internal enum class StaffAlertKind {
    ApprovalAnswered,
    ApprovalSentByMechanic,
    ApprovalRequestExpired,
    ApprovalRequestLocked,
    AnswerFlagged,
    ApprovalEmailFailed,
    Unknown,
}

internal object StaffAlertKindSerializer :
    TolerantEnumSerializer<StaffAlertKind>("StaffAlertKind", StaffAlertKind.entries, StaffAlertKind.Unknown)

/** One alert for the signed-in staff member. The customer comment is customer text and never logged. */
@Serializable
internal data class StaffAlertDto(
    val id: String,
    val jobId: String,
    val jobNumber: String,
    val registration: String,
    val kind: StaffAlertKind,
    val approvedCount: Int? = null,
    val declinedCount: Int? = null,
    val customerComment: String? = null,
    val estimateVersion: Int? = null,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val readAt: Instant? = null,
) {
    val unread get() = readAt == null

    override fun toString() = "StaffAlertDto(id=$id, kind=$kind, unread=$unread)"
}

@Serializable
internal data class StaffAlertsDto(
    val unreadCount: Int,
    val alerts: List<StaffAlertDto> = emptyList(),
)

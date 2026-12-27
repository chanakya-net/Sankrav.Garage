package com.sankrav.garage.core.work

import com.sankrav.garage.core.api.InstantSerializer
import com.sankrav.garage.core.api.JobWorkStatus
import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable
internal data class LineDecisionDto(
    val decision: String,
    val quantity: String,
    val unitPricePaise: Long?,
    val customerNote: String?,
    val customerComment: String?,
    val method: String,
    val estimateVersion: Int?,
    @Serializable(with = InstantSerializer::class)
    val at: Instant,
)

@Serializable
internal data class WorkEntryDto(
    val id: String,
    val lineId: String,
    val quantity: String,
    val kind: String,
    val reason: String?,
    val onDeclinedLine: Boolean,
    val memberId: String,
    val memberName: String,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
)

@Serializable
internal data class JobLineDto(
    val id: String,
    val kind: String,
    val description: String,
    val reasonNeeded: String?,
    val impactIfNotDone: String?,
    val unit: String,
    val plannedQuantity: String,
    val unitPricePaise: Long?,
    val plannedTotalPaise: Long?,
    val isPriced: Boolean,
    val usedQuantity: String,
    val status: String,
    val need: String,
    val attention: String,
    val decision: LineDecisionDto?,
    val proposedBy: String,
    val proposedByName: String,
    val favouriteId: String?,
    val entries: List<WorkEntryDto>,
    @Serializable(with = InstantSerializer::class)
    val updatedAt: Instant,
)

@Serializable
internal data class EstimateSummaryDto(
    val documentId: String,
    val version: Int,
    val totalPaise: Long?,
    val needsApprovalPaise: Long?,
    val needsApprovalCount: Int,
    val decision: String?,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    val createdByName: String,
    val approvalLineIds: List<String>,
)

@Serializable
internal data class ApprovalRequestDto(
    val id: String,
    val documentId: String,
    val estimateVersion: Int,
    val status: String,
    val recipientEmailMasked: String,
    val emailStatus: String,
    @Serializable(with = InstantSerializer::class)
    val sentAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val expiresAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val firstOpenedAt: Instant?,
    val failedIdentityChecks: Int,
    val sentBy: String,
    val sentByName: String,
    val senderChangedContact: Boolean,
    val canResend: Boolean,
    val canCancel: Boolean,
)

@Serializable
internal data class ApprovalLineDto(
    val jobLineId: String,
    val description: String,
    val decision: String,
    val quantity: String,
    val unitPricePaise: Long?,
    val customerNote: String?,
)

@Serializable
internal data class ApprovalDto(
    val id: String,
    val documentId: String,
    val estimateVersion: Int,
    val decision: String,
    val method: String,
    val approvedByName: String,
    val customerComment: String?,
    val evidenceNote: String?,
    val recipientEmailMasked: String?,
    val concern: String,
    val recordedByName: String?,
    @Serializable(with = InstantSerializer::class)
    val at: Instant,
    val lines: List<ApprovalLineDto>,
)

@Serializable
internal data class HandoverDto(
    @Serializable(with = InstantSerializer::class)
    val completedAt: Instant?,
    @Serializable(with = InstantSerializer::class)
    val deliveredAt: Instant?,
    val externalBillNumber: String?,
    val differenceReason: String?,
    val latestCompletionDocumentId: String?,
    val latestCompletionVersion: Int?,
    val completionTotalPaise: Long?,
)

@Serializable
internal data class WorkPermissionsDto(
    val canEditLines: Boolean,
    val canSeePrices: Boolean,
    val canSetPrices: Boolean,
    val canSendForApproval: Boolean,
    val canRecordApproval: Boolean,
    val canCompleteAndDeliver: Boolean,
    val canEditCustomer: Boolean,
)

@Serializable
internal data class JobWorkDto(
    val jobId: String,
    val jobNumber: String,
    val revision: Int,
    val workStatus: JobWorkStatus,
    val approvalState: String,
    val timeZone: String,
    val permissions: WorkPermissionsDto,
    val customerHasEmail: Boolean,
    val customerPhoneUsable: Boolean,
    /** The approval link goes by WhatsApp first, so a customer without an email address can still get it. */
    val customerGetsWhatsApp: Boolean = false,
    val plannedTotalPaise: Long?,
    val approvedTotalPaise: Long?,
    val actualTotalPaise: Long?,
    val lines: List<JobLineDto>,
    val estimates: List<EstimateSummaryDto>,
    val openRequest: ApprovalRequestDto?,
    val requests: List<ApprovalRequestDto>,
    val approvals: List<ApprovalDto>,
    val handover: HandoverDto,
)

@Serializable
internal data class WorkDocumentResult(
    val document: DocumentVersionDto,
    val replayed: Boolean,
    val work: JobWorkDto,
)

@Serializable
internal data class FavouriteDto(
    val id: String,
    val kind: String,
    val description: String,
    val reasonNeeded: String?,
    val impactIfNotDone: String?,
    val unit: String,
    val unitPricePaise: Long?,
)

@Serializable
internal data class DocumentVersionDto(
    val id: String,
    val jobId: String,
    val kind: String,
    val version: Int,
    val language: String,
)

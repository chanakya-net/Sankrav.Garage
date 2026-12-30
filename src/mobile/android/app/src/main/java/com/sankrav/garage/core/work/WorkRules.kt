package com.sankrav.garage.core.work

import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType

internal val WorkshopRole.desk: Boolean
    get() = this == WorkshopRole.Owner || this == WorkshopRole.Manager || this == WorkshopRole.Adviser

private fun JobLineDto.validNotes() = ItemDraft.validReason(reasonNeeded.orEmpty()) && ItemDraft.validReason(impactIfNotDone.orEmpty())

internal val JobLineDto.canRecordUsage: Boolean
    get() = status == "Covered" && decision?.decision != "Declined"

internal val JobLineDto.canCorrectUsage: Boolean
    get() = status in setOf("Covered", "NeedsApproval", "NotPriced", "Declined") && usedQuantity.toBigDecimalOrNull()?.signum() == 1

/** Decisions must target exactly the frozen lines, not a fresh list that merely has the same size. */
internal class WorkRules(
    val work: JobWorkDto,
    private val workspace: Workspace,
) {
    private val permissions = work.permissions
    val desk = workspace.role.desk

    // Finished jobs are listed separately and can still be delivered.
    val completed = work.workStatus == JobWorkStatus.WorkComplete
    val open = !completed && work.workStatus in JobWorkStatus.ACTIVE && workspace.role != WorkshopRole.Unknown
    val canEditCustomer = !completed && desk && permissions.canEditCustomer
    val canEdit = open && permissions.canEditLines
    val seePrices = permissions.canSeePrices
    val setPrices = canEdit && seePrices && permissions.canSetPrices
    val canSend = open && permissions.canSendForApproval && seePrices

    // Waiting can include unused lines. Only the server can check coverage at the quantities actually charged.
    val canComplete = open && desk && permissions.canCompleteAndDeliver
    val canDeliver =
        completed && desk && permissions.canCompleteAndDeliver &&
            work.handover.completedAt != null && work.handover.latestCompletionDocumentId != null

    // The approved total includes removed lines. Never reconstruct it from visible lines.
    val differs = work.actualTotalPaise != null && work.actualTotalPaise != work.approvedTotalPaise
    val latest = work.estimates.maxByOrNull { it.version }
    val waiting = work.lines.filter { it.status == "NeedsApproval" }
    private val unanswered = latest?.takeIf { it.decision == null && it.approvalLineIds.isNotEmpty() }
    val asked = unanswered?.let(::frozenLines).orEmpty()
    val stale = open && (waiting.isNotEmpty() || unanswered != null) && asked.isEmpty()
    val missing = if (open) waiting.filterNot { it.validNotes() }.map { it.id }.toSet() else emptySet()
    val canMake = canSend && stale
    val canRecord = open && desk && permissions.canRecordApproval && asked.isNotEmpty()
    val requests = (work.requests + listOfNotNull(work.openRequest)).distinctBy { it.id }
    val pendingLink =
        requests.firstOrNull {
            open && asked.isNotEmpty() && it.documentId == latest?.documentId && it.status in setOf("Sent", "Opened")
        }
    val canReach = work.customerHasEmail || work.customerGetsWhatsApp
    private val eligible = canSend && asked.isNotEmpty() && canReach && work.customerPhoneUsable
    val canEmail = eligible && work.openRequest?.documentId != latest?.documentId && requests.firstOrNull()?.let(::canResend) != true

    fun editableLine(id: String): JobLineDto? = if (canEdit) work.lines.singleOrNull { it.id == id && it.status != "Declined" } else null

    // Frozen operations still require the current role and job permissions, even under the same member ID.
    fun mayRetry(type: CommandType): Boolean =
        when (type) {
            CommandType.Estimate -> canSend
            CommandType.Completion -> canComplete
            CommandType.WorkEntry -> canEdit
            CommandType.OpenJob, CommandType.IntakeReceipt -> false
        }

    fun canResend(request: ApprovalRequestDto) = eligible && request.canResend && request.documentId == latest?.documentId

    fun canCancel(request: ApprovalRequestDto) = open && request.canCancel && (desk || request.sentBy == workspace.memberId)

    private fun frozenLines(estimate: EstimateSummaryDto): List<JobLineDto> {
        val ids = estimate.approvalLineIds
        val byId = waiting.associateBy { it.id }
        if (ids.size != estimate.needsApprovalCount || ids.size != byId.size || ids.toSet() != byId.keys) return emptyList()
        return ids.map(byId::getValue).takeIf { lines -> lines.none { it.updatedAt > estimate.createdAt } }.orEmpty()
    }
}

internal fun documentLanguage(language: String): String =
    when (language) {
        "bn", "gu", "hi", "kn", "ml", "mr", "ta", "te" -> "$language-IN"
        else -> "en-IN"
    }

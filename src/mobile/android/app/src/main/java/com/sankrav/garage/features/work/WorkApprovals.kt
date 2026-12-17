package com.sankrav.garage.features.work

import androidx.compose.foundation.layout.FlowRow
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.ApprovalDto
import com.sankrav.garage.core.work.ApprovalRequestDto
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Tone

@Composable
internal fun Estimates(
    rules: WorkRules,
    model: WorkModel,
) {
    val language = LocalConfiguration.current.locales[0].language
    val enabled = model.state.writeable
    val latest = rules.latest
    SectionHeader(stringResource(R.string.work_estimates_title))
    WorkCard {
        if (latest == null) {
            Text(stringResource(R.string.work_no_estimates))
        } else {
            val label =
                if (latest.decision == null) {
                    stringResource(R.string.work_estimate_waiting, latest.version.toString(), latest.needsApprovalCount.toString())
                } else {
                    stringResource(R.string.documents_version_badge, latest.version.toString()) + " · " +
                        stringResource(decision(latest.decision))
                }
            Text(label, style = MaterialTheme.typography.titleMedium)
            Text(stringResource(R.string.work_estimate_made_at, stamp(latest.createdAt, rules), latest.createdByName))
            if (rules.seePrices) latest.totalPaise?.let { Text(MoneyMath.formatRupees(it), style = NumberType.body) }
            if (rules.stale) NoticeBanner(stringResource(R.string.work_estimate_changed_hint), Tone.Warning)
        }
        if (rules.missing.isNotEmpty()) NoticeBanner(stringResource(R.string.error_estimate_reasons_missing), Tone.Warning)
        if (rules.canMake) Action(R.string.work_create_estimate, enabled = enabled && rules.missing.isEmpty()) { model.estimate(language) }
        EmailAction(rules, model)
        if (rules.canRecord && latest != null) {
            Action(R.string.work_record_approval, Style.Secondary, enabled && rules.missing.isEmpty()) {
                model.edit(AnswerDraft(latest.documentId))
            }
        }
    }
}

@Composable
private fun EmailAction(
    rules: WorkRules,
    model: WorkModel,
) {
    val enabled = model.state.writeable
    if (rules.canSend && rules.asked.isNotEmpty()) {
        val problem =
            when {
                !rules.work.customerHasEmail -> R.string.work_no_email_for_approval
                !rules.work.customerPhoneUsable -> R.string.work_no_phone_for_approval
                else -> null
            }
        if (problem != null) {
            Text(stringResource(problem))
            if (rules.canEditCustomer) WorkLink(R.string.intake_edit_customer, !model.state.stale, model::editCustomer)
        } else if (rules.canEmail) {
            Action(R.string.work_send_for_approval, enabled = enabled, onClick = model::email)
        }
    }
}

@Composable
internal fun ApprovalRequest(
    request: ApprovalRequestDto,
    rules: WorkRules,
    model: WorkModel,
) {
    WorkCard {
        Text(stringResource(requestStatus(request.status)), style = MaterialTheme.typography.titleMedium)
        Text(stringResource(R.string.work_request_sent_by, request.sentByName, request.estimateVersion.toString()))
        val email =
            when (request.emailStatus) {
                "Sent" -> R.string.work_email_status_sent
                "Queued" -> R.string.work_email_status_queued
                "Failed" -> R.string.work_email_status_failed
                else -> R.string.error_generic
            }
        Text(request.recipientEmailMasked + " · " + stringResource(email))
        Text(stringResource(R.string.work_request_sent_at, stamp(request.sentAt, rules)))
        request.firstOpenedAt?.let { Text(stringResource(R.string.work_request_opened_at, stamp(it, rules))) }
        Text(stringResource(R.string.work_request_expires_at, stamp(request.expiresAt, rules)))
        if (request.senderChangedContact) NoticeBanner(stringResource(R.string.work_sender_changed_contact), Tone.Warning)
        FlowRow {
            if (rules.canResend(request)) WorkLink(R.string.work_resend, model.state.writeable) { model.request(request.id, false) }
            if (rules.canCancel(request)) WorkLink(R.string.work_cancel_request, model.state.writeable) { model.request(request.id, true) }
        }
    }
}

@Composable
internal fun RecordedAnswer(
    answer: ApprovalDto,
    rules: WorkRules,
) {
    WorkCard {
        Text(stringResource(decision(answer.decision)), style = MaterialTheme.typography.titleMedium)
        Text(stringResource(R.string.work_answered_at, stamp(answer.at, rules), answer.estimateVersion.toString()))
        Text(answer.approvedByName + " · " + stringResource(methodLabel(answer.method)))
        answer.recordedByName?.let { Text(stringResource(R.string.work_recorded_by, it)) }
        answer.customerComment?.let { Text(it) }
        answer.evidenceNote?.let { Text(it) }
        when (answer.concern) {
            "StaffAddress" -> NoticeBanner(stringResource(R.string.work_concern_staff_address), Tone.Warning)
            "SenderChangedContact" -> NoticeBanner(stringResource(R.string.work_concern_sender_changed_contact), Tone.Warning)
        }
        answer.lines.forEach {
            HorizontalDivider()
            Text(it.description + " · " + stringResource(decision(it.decision)))
            it.customerNote?.let { note -> Text(note) }
        }
    }
}

@Composable
internal fun Handover(
    rules: WorkRules,
    model: WorkModel,
) {
    val work = rules.work
    val summary = work.handover
    val bill = summary.externalBillNumber.orEmpty()
    SectionHeader(stringResource(R.string.work_handover_title))
    WorkCard {
        if (work.workStatus == JobWorkStatus.Delivered) NoticeBanner(stringResource(R.string.work_delivered_note), Tone.Success)
        summary.latestCompletionVersion?.let {
            Text(stringResource(R.string.work_completion_saved, it.toString()), style = MaterialTheme.typography.titleMedium)
            if (rules.seePrices) {
                summary.completionTotalPaise?.let { amount ->
                    Text(MoneyMath.formatRupees(amount), style = NumberType.body)
                }
            }
            summary.differenceReason?.let { reason -> Text(reason) }
        }
        if (bill.isNotBlank()) Text(stringResource(R.string.work_bill_number_shown, bill))
        if (rules.canComplete) {
            Action(R.string.work_complete_job, Style.Secondary, model.state.writeable) {
                model.edit(FinishDraft(false, bill, summary.differenceReason.orEmpty()))
            }
        }
        if (rules.canDeliver) Action(R.string.work_deliver_job, enabled = model.state.writeable) { model.edit(FinishDraft(true, bill)) }
    }
}

private fun requestStatus(status: String) =
    when (status) {
        "Opened" -> R.string.work_request_status_opened
        "Sent" -> R.string.work_request_status_sent
        "Expired" -> R.string.work_request_status_expired
        "Cancelled" -> R.string.work_request_status_cancelled
        "Replaced" -> R.string.work_request_status_replaced
        "Locked" -> R.string.work_request_status_locked
        else -> decision(status)
    }

internal fun methodLabel(method: String) =
    when (method) {
        "OnlineLink" -> R.string.work_method_online_link
        "Phone" -> R.string.work_method_phone
        "InPerson" -> R.string.work_method_in_person
        "Message" -> R.string.work_method_message
        else -> R.string.error_generic
    }

private fun decision(value: String) =
    when (value) {
        "Approved" -> R.string.work_decision_approved
        "Declined" -> R.string.work_decision_declined
        "PartlyApproved" -> R.string.work_decision_partly_approved
        else -> R.string.error_generic
    }

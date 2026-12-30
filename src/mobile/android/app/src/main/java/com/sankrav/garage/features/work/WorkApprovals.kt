package com.sankrav.garage.features.work

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.ApprovalDto
import com.sankrav.garage.core.work.ApprovalRequestDto
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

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
                !rules.canReach -> R.string.work_no_email_for_approval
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
internal fun PendingLink(openHistory: () -> Unit) {
    val color = toneColors(Tone.Warning).content
    Row(
        Modifier
            .fillMaxWidth()
            .heightIn(min = Scale.target)
            .testTag("pending-approval-link")
            .clickable(onClick = openHistory)
            .padding(horizontal = Scale.sm, vertical = Scale.xs),
        horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(painterResource(R.drawable.ic_schedule), null, Modifier.size(Scale.iconSm), tint = color)
        Text(stringResource(R.string.work_link_pending), style = MaterialTheme.typography.labelMedium, color = color)
        Icon(painterResource(R.drawable.ic_chevron_right), null, Modifier.size(Scale.iconSm), tint = color)
    }
}

@Composable
internal fun ApprovalHistory(
    rules: WorkRules,
    model: WorkModel,
    initialLinks: Boolean,
    dismiss: () -> Unit,
) {
    val answers = rules.work.approvals
    val links = rules.requests
    var showLinks by rememberSaveable(rules.work.jobId) { mutableStateOf(answers.isEmpty() || initialLinks) }
    GarageSheet(onDismiss = dismiss, title = stringResource(R.string.work_approval_history)) {
        if (answers.isNotEmpty() && links.isNotEmpty()) {
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                listOf(R.string.work_decisions, R.string.work_requests_title).forEachIndexed { index, label ->
                    val isLinks = index == 1
                    SegmentedButton(
                        selected = showLinks == isLinks,
                        onClick = { showLinks = isLinks },
                        shape = SegmentedButtonDefaults.itemShape(index, 2),
                        modifier = Modifier.testTag(if (isLinks) "approval-links" else "approval-decisions"),
                    ) { Text(stringResource(label)) }
                }
            }
        }
        if (answers.isEmpty() || (showLinks && links.isNotEmpty())) {
            links.sortedByDescending { it.sentAt }.forEach { request ->
                ApprovalRequest(request, rules, model.state.writeable) { cancel ->
                    dismiss()
                    model.request(request.id, cancel)
                }
            }
        } else {
            answers.sortedByDescending { it.at }.forEach { RecordedAnswer(it, rules) }
        }
    }
}

@Composable
private fun ApprovalRequest(
    request: ApprovalRequestDto,
    rules: WorkRules,
    enabled: Boolean,
    act: (Boolean) -> Unit,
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
        if (rules.canResend(request) || rules.canCancel(request)) {
            FlowRow {
                if (rules.canResend(request)) WorkLink(R.string.work_resend, enabled) { act(false) }
                if (rules.canCancel(request)) WorkLink(R.string.work_cancel_request, enabled) { act(true) }
            }
        }
    }
}

@Composable
private fun RecordedAnswer(
    answer: ApprovalDto,
    rules: WorkRules,
) {
    WorkCard {
        val approved = answer.lines.count { it.decision == "Approved" }
        val total = localizedCount(answer.lines.size.toLong())
        val count = stringResource(R.string.work_approval_count, localizedCount(approved.toLong()), total)
        Text(
            stringResource(decision(answer.decision)) + " · " + count,
            style = MaterialTheme.typography.titleMedium,
        )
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

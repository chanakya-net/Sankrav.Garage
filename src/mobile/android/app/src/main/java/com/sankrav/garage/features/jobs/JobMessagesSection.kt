package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobMessageBlock
import com.sankrav.garage.core.api.JobMessageDto
import com.sankrav.garage.core.api.JobMessageKind
import com.sankrav.garage.core.api.JobMessageStatus
import com.sankrav.garage.core.api.JobMessagesDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** WhatsApp messages to the customer, with a button that names the number. Hidden while messaging is off. */
@Composable
internal fun JobMessagesSection(
    messages: JobMessages,
    workspace: Workspace,
    job: JobDetailDto,
) {
    val state by messages.state.collectAsStateWithLifecycle()
    // Closing the job changes the answer. An edited customer does not change the job: see customerChanged.
    LaunchedEffect(workspace.epoch, job) { messages.follow(workspace, job.id) }
    val view = state.view?.takeIf { it.enabled && state.jobId == job.id } ?: return
    Column(
        Modifier.fillMaxWidth().testTag("job-messages"),
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        Text(stringResource(R.string.jobs_messages_title), style = MaterialTheme.typography.titleSmall)
        view.messages.forEachIndexed { index, message -> SentMessage(message, job.timeZone, newest = index == 0) }
        state.problem?.let { NoticeBanner(stringResource(it.message), Tone.Danger) }
        MessageOptions(view, state.sending) { kind, recipient -> messages.send(workspace, job.id, kind, recipient) }
    }
}

@Composable
private fun SentMessage(
    message: JobMessageDto,
    timeZone: String,
    newest: Boolean,
) {
    // Only the newest status is read out when it changes, not the whole list.
    val announced = if (newest) Modifier.semantics { liveRegion = LiveRegionMode.Polite } else Modifier
    val scheme = MaterialTheme.colorScheme
    val sentAt = WorkshopDates.formatStamp(message.requestedAt.toString(), timeZone, currentLocale())
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        message.kind.title?.let { Text(stringResource(it), style = MaterialTheme.typography.bodyLarge) }
        Text(message.recipientPhone, style = MaterialTheme.typography.bodyMedium)
        message.status.label?.let {
            Text(
                stringResource(it),
                modifier = announced.testTag("message-status"),
                style = MaterialTheme.typography.titleSmall,
                color = if (message.status == JobMessageStatus.Failed) scheme.error else scheme.onSurface,
            )
        }
        Text(
            stringResource(R.string.jobs_detail_by_at, message.requestedByName, sentAt),
            style = MaterialTheme.typography.bodySmall,
            color = scheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun MessageOptions(
    view: JobMessagesDto,
    sending: Boolean,
    send: (JobMessageKind, String) -> Unit,
) {
    val phone = view.recipientPhone
    val recipient = view.recipientKey
    view.options.filter { it.kind == JobMessageKind.JobReceived }.forEach { option ->
        val reason = option.blocked?.explanation
        if (reason != null) {
            Hint(reason, Modifier.testTag("message-blocked"))
        } else if (option.blocked == null && phone != null && recipient != null) {
            Hint(R.string.jobs_messages_about_job_received)
            OutlinedButton(
                onClick = { send(option.kind, recipient) },
                modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("send-message-" + option.kind.name),
                enabled = !sending,
                shape = Scale.corner,
            ) { Text(stringResource(R.string.jobs_messages_send, phone)) }
        }
    }
}

@Composable
private fun Hint(
    @StringRes text: Int,
    modifier: Modifier = Modifier,
) {
    Text(
        stringResource(text),
        modifier = modifier,
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

private val JobMessageKind.title: Int?
    get() = if (this == JobMessageKind.JobReceived) R.string.jobs_messages_kind_job_received else null

/** Only what staff can act on. A closed job and a message already listed above need no words. */
private val JobMessageBlock.explanation: Int?
    get() =
        when (this) {
            JobMessageBlock.PhoneNotIndian -> R.string.error_message_phone_not_indian
            JobMessageBlock.TemplateUnavailable -> R.string.error_message_template_unavailable
            JobMessageBlock.ConsentDeclined -> R.string.error_message_consent_declined
            JobMessageBlock.ConsentMissing -> R.string.error_message_consent_missing
            else -> null
        }

private val JobMessageStatus.label: Int?
    get() =
        when (this) {
            JobMessageStatus.Waiting -> R.string.jobs_messages_status_waiting
            JobMessageStatus.Queued -> R.string.jobs_messages_status_queued
            JobMessageStatus.Sent -> R.string.jobs_messages_status_sent
            JobMessageStatus.Delivered -> R.string.jobs_messages_status_delivered
            JobMessageStatus.Read -> R.string.jobs_messages_status_read
            JobMessageStatus.Failed -> R.string.jobs_messages_status_failed
            JobMessageStatus.Unconfirmed -> R.string.jobs_messages_status_unconfirmed
            JobMessageStatus.Unknown -> null
        }

package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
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
import com.sankrav.garage.core.ui.StatusLabel
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

/** WhatsApp messages card on Intake, with live status pills, a way to stop a held back message and a send action naming the number. */
@Composable
internal fun JobMessagesSection(
    messages: JobMessages,
    workspace: Workspace,
    job: JobDetailDto,
) {
    val state by messages.state.collectAsStateWithLifecycle()
    LaunchedEffect(workspace.epoch, job) { messages.follow(workspace, job.id) }
    val view = state.view?.takeIf { it.enabled && state.jobId == job.id } ?: return
    val scheme = MaterialTheme.colorScheme
    val success = toneColors(Tone.Success)
    Surface(
        modifier = Modifier.fillMaxWidth().testTag("job-messages"),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                Surface(Modifier.size(Scale.avatar), shape = Scale.corner, color = success.container, contentColor = success.content) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(painterResource(R.drawable.ic_chat), contentDescription = null, modifier = Modifier.size(Scale.icon))
                    }
                }
                Text(stringResource(R.string.jobs_messages_title), style = MaterialTheme.typography.titleMedium, color = scheme.onSurface)
            }
            view.messages.forEachIndexed { index, message ->
                SentMessage(message, job.timeZone, newest = index == 0)
                message.stoppableUntil?.let { leavesAt ->
                    HeldBack(leavesAt, job.timeZone, enabled = !state.sending) { messages.stop(workspace, job.id, message.id) }
                }
            }
            state.problem?.let { NoticeBanner(stringResource(it.message), Tone.Danger) }
            MessageOptions(view, state.sending) { kind, recipient -> messages.send(workspace, job.id, kind, recipient) }
        }
    }
}

@Composable
private fun SentMessage(
    message: JobMessageDto,
    timeZone: String,
    newest: Boolean,
) {
    val announced = if (newest) Modifier.semantics { liveRegion = LiveRegionMode.Polite } else Modifier
    val scheme = MaterialTheme.colorScheme
    val sentAt = WorkshopDates.formatStamp(message.requestedAt.toString(), timeZone, currentLocale())
    val fullSentence = message.status in fullSentences
    Surface(Modifier.fillMaxWidth(), shape = Scale.tile, color = scheme.surfaceContainerLow) {
        Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Row(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                message.kind.title?.let { Text(stringResource(it), style = MaterialTheme.typography.titleSmall, color = scheme.onSurface) }
                if (!fullSentence) {
                    message.status.label?.let {
                        StatusLabel(stringResource(it), message.status.tone, announced.testTag("message-status"))
                    }
                }
            }
            if (fullSentence) {
                message.status.label?.let {
                    NoticeBanner(
                        stringResource(it),
                        message.status.tone,
                        announced.testTag("message-status"),
                        announce = false,
                    )
                }
            }
            Text(message.recipientPhone, style = MaterialTheme.typography.bodyMedium, color = scheme.onSurface)
            Text(
                stringResource(R.string.jobs_detail_by_at, message.requestedByName, sentAt),
                style = MaterialTheme.typography.bodySmall,
                color = scheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun HeldBack(
    leavesAt: Instant,
    timeZone: String,
    enabled: Boolean,
    stop: () -> Unit,
) {
    val time = WorkshopDates.formatStamp(leavesAt.toString(), timeZone, currentLocale())
    Text(
        stringResource(R.string.jobs_messages_leaves_at, time),
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
    FilledTonalButton(
        onClick = stop,
        modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("stop-message"),
        enabled = enabled,
        shape = Scale.corner,
    ) {
        Text(stringResource(R.string.jobs_messages_stop))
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
    // Several messages are usually blocked for the same reason, which is said once.
    view.options.mapNotNull { it.blocked?.explanation }.distinct().forEach { reason ->
        NoticeBanner(stringResource(reason), Tone.Warning, Modifier.testTag("message-blocked"))
    }
    view.options.filter { it.blocked == null }.forEach { option ->
        val about = option.kind.about
        if (about != null && phone != null && recipient != null) {
            Hint(about)
            FilledTonalButton(
                onClick = { send(option.kind, recipient) },
                modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("send-message-" + option.kind.name),
                enabled = !sending,
                shape = Scale.corner,
            ) {
                Icon(painterResource(R.drawable.ic_send), contentDescription = null, modifier = Modifier.size(Scale.iconSm))
                Text(stringResource(R.string.jobs_messages_send, phone), Modifier.padding(start = Scale.sm))
            }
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
    get() =
        when (this) {
            JobMessageKind.JobReceived -> R.string.jobs_messages_kind_job_received
            JobMessageKind.JobDelayed -> R.string.jobs_messages_kind_job_delayed
            JobMessageKind.VehicleReady -> R.string.jobs_messages_kind_vehicle_ready
            JobMessageKind.JobCancelled -> R.string.jobs_messages_kind_job_cancelled
            JobMessageKind.Unknown -> null
        }

private val JobMessageKind.about: Int?
    get() =
        when (this) {
            JobMessageKind.JobReceived -> R.string.jobs_messages_about_job_received
            JobMessageKind.JobDelayed -> R.string.jobs_messages_about_job_delayed
            JobMessageKind.VehicleReady -> R.string.jobs_messages_about_vehicle_ready
            JobMessageKind.JobCancelled -> R.string.jobs_messages_about_job_cancelled
            JobMessageKind.Unknown -> null
        }

/** These say what to do next, which does not fit in a pill. */
private val fullSentences = setOf(JobMessageStatus.Failed, JobMessageStatus.Unconfirmed, JobMessageStatus.Stopped)

private val JobMessageStatus.tone: Tone
    get() =
        when (this) {
            JobMessageStatus.Delivered, JobMessageStatus.Read -> Tone.Success
            JobMessageStatus.Failed -> Tone.Danger
            JobMessageStatus.Unconfirmed -> Tone.Warning
            else -> Tone.Info
        }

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
            JobMessageStatus.Stopped -> R.string.jobs_messages_status_stopped
            JobMessageStatus.Unknown -> null
        }

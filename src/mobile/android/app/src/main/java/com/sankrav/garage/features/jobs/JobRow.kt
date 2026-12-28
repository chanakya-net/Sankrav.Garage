package com.sankrav.garage.features.jobs

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.StatusLabel
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant
import java.time.LocalDate
import java.util.Locale

/** What one Job Book row says beyond the job itself, worked out in the workshop's time zone. */
internal data class RowFacts(
    val overdue: Boolean,
    val ageing: Boolean,
    val delayed: Boolean,
    val due: TextValue?,
    val ageingText: TextValue?,
    val opened: TextValue,
) {
    /** Overdue or ageing rows carry the strong accent; delayed rows the warning accent. */
    val accent: Tone?
        get() =
            when {
                overdue || ageing -> Tone.Overdue
                delayed -> Tone.Delay
                else -> null
            }
}

/** Ageing shows only to owners and managers and only when the server flags it; it is never inferred from days open. */
internal fun rowFacts(
    job: JobSummaryDto,
    timeZone: String,
    seesAgeing: Boolean,
    now: Instant,
    locale: Locale,
): RowFacts {
    val status = JobStatus.fromRaw(job.workStatus.name)
    val overdue = status != null && WorkshopDates.isHandoverOverdue(job.expectedHandover?.toString(), status, timeZone, now)
    val ageing = seesAgeing && job.isAgeing
    return RowFacts(
        overdue = overdue,
        ageing = ageing,
        delayed = job.delayReason.isDelay,
        due = job.expectedHandover?.let { dueText(it, overdue, locale) },
        ageingText = TextValue.Resource(R.string.jobs_ageing, listOf(job.daysOpen.toString())).takeIf { ageing },
        opened = TextValue.Resource(R.string.jobs_opened_at, listOf(WorkshopDates.formatShort(job.openedAt.toString(), timeZone, locale))),
    )
}

internal val JobDelayReason.isDelay: Boolean
    get() = this == JobDelayReason.WaitingForApproval || this == JobDelayReason.WaitingForParts

internal fun dueText(
    date: LocalDate,
    overdue: Boolean,
    locale: Locale,
): TextValue {
    val label = if (overdue) R.string.jobs_overdue else R.string.jobs_due_on
    return TextValue.Resource(label, listOf(WorkshopDates.formatDate(date, locale)))
}

internal fun statusTone(status: JobWorkStatus): Tone =
    when (status) {
        JobWorkStatus.Open -> Tone.Open
        JobWorkStatus.InProgress -> Tone.InProgress
        JobWorkStatus.WorkComplete -> Tone.WorkComplete
        JobWorkStatus.Delivered -> Tone.Delivered
        JobWorkStatus.Cancelled -> Tone.Cancelled
        else -> Tone.Neutral
    }

internal enum class DeadlineSection(
    val label: Int,
) {
    Overdue(R.string.ui_overdue),
    Upcoming(R.string.ui_upcoming),
    Undated(R.string.ui_undated),
    Complete(R.string.jobs_status_work_complete),
    Delivered(R.string.jobs_status_delivered),
    Cancelled(R.string.jobs_status_cancelled),
}

internal fun deadlineSection(
    job: JobSummaryDto,
    zone: String,
    now: Instant,
): DeadlineSection =
    when (job.workStatus) {
        JobWorkStatus.Delivered -> {
            DeadlineSection.Delivered
        }

        JobWorkStatus.Cancelled -> {
            DeadlineSection.Cancelled
        }

        JobWorkStatus.WorkComplete -> {
            DeadlineSection.Complete
        }

        else -> {
            val status = JobStatus.fromRaw(job.workStatus.name)
            val date = job.expectedHandover
            when {
                date == null -> DeadlineSection.Undated
                status != null && WorkshopDates.isHandoverOverdue(date.toString(), status, zone, now) -> DeadlineSection.Overdue
                else -> DeadlineSection.Upcoming
            }
        }
    }

/** Workshop job card: Indian HSRP plate, status pill, vehicle/customer summary, urgency bar and tabular job number. */
@Composable
internal fun JobRow(
    job: JobSummaryDto,
    facts: RowFacts,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val accent = facts.accent?.let { toneColors(it).accent }
    Surface(
        modifier = modifier.fillMaxWidth().selectable(selected = selected, role = Role.Button, onClick = onClick),
        shape = Scale.corner,
        color = if (selected) scheme.primaryContainer else scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, if (selected) scheme.primary else scheme.outlineVariant),
    ) {
        Box(Modifier.fillMaxWidth()) {
            if (accent != null) {
                Box(Modifier.matchParentSize()) { Box(Modifier.width(Scale.accentBar).fillMaxHeight().background(accent)) }
            }
            Column(
                Modifier.fillMaxWidth().padding(Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
            ) {
                FlowRow(
                    Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalArrangement = Arrangement.spacedBy(Scale.xs),
                    itemVerticalAlignment = Alignment.CenterVertically,
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                        Icon(painterResource(R.drawable.ic_car), null, Modifier.size(Scale.icon))
                        Text(stringResource(R.string.jobs_job_number, jobNumberText(job.jobNumber)), style = NumberType.title)
                    }
                    StatusLabel(status(job.workStatus).resolve(), statusTone(job.workStatus))
                }
                VehicleAndCustomer(job)
                if (facts.due != null || facts.delayed || facts.ageing) CardFooter(job, facts)
            }
        }
    }
}

@Composable
private fun VehicleAndCustomer(job: JobSummaryDto) {
    val scheme = MaterialTheme.colorScheme
    val make = job.makeModel?.takeIf { it.isNotBlank() }
    val assignee = job.assignee?.displayName
    val number = PhoneFormat.dialNumber(job.customerPhone)
    val context = LocalContext.current
    val callLabel = stringResource(R.string.ui_count, stringResource(R.string.jobs_call_customer), job.customerName)
    FlowRow(
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        PlateBadge(job.registrationNumber)
        if (make != null) Text(make, style = MaterialTheme.typography.bodyMedium, color = scheme.onSurface)
    }
    Row(
        Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Icon(painterResource(R.drawable.ic_person), null, Modifier.size(Scale.iconSm), tint = scheme.onSurfaceVariant)
                Text(
                    job.customerName,
                    style = MaterialTheme.typography.bodyMedium,
                    color = scheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            if (assignee != null) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                ) {
                    Icon(
                        painterResource(R.drawable.ic_tools),
                        contentDescription = stringResource(R.string.jobs_detail_assignee),
                        modifier = Modifier.size(Scale.iconSm),
                        tint = scheme.onSurfaceVariant,
                    )
                    Text(
                        assignee,
                        style = MaterialTheme.typography.bodySmall,
                        color = scheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
        if (number != null) {
            IconButton(
                onClick = {
                    try {
                        context.startActivity(Intent(Intent.ACTION_DIAL, Uri.fromParts("tel", number, null)))
                    } catch (_: ActivityNotFoundException) {
                        // Some tablets have no dialer; tapping the job still shows the full number.
                    }
                },
                modifier = Modifier.size(Scale.target),
                colors =
                    IconButtonDefaults.iconButtonColors(
                        containerColor = scheme.surfaceContainerLow,
                        contentColor = scheme.primary,
                    ),
            ) {
                Icon(
                    painterResource(R.drawable.ic_call),
                    contentDescription = callLabel,
                    modifier = Modifier.size(Scale.icon),
                )
            }
        }
    }
}

@Composable
private fun CardFooter(
    job: JobSummaryDto,
    facts: RowFacts,
) {
    val scheme = MaterialTheme.colorScheme
    val dueColor = if (facts.overdue) toneColors(Tone.Danger).content else scheme.onSurfaceVariant
    FlowRow(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        facts.due?.let { due ->
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Icon(
                    painterResource(if (facts.overdue) R.drawable.ic_warning else R.drawable.ic_calendar),
                    contentDescription = null,
                    modifier = Modifier.size(Scale.iconSm),
                    tint = dueColor,
                )
                Text(due.resolve(), style = MaterialTheme.typography.labelMedium, color = dueColor)
            }
        }
        if (facts.delayed) StatusLabel(delay(job.delayReason).resolve(), Tone.Delay)
        facts.ageingText?.let { StatusLabel(it.resolve(), Tone.Overdue) }
    }
}

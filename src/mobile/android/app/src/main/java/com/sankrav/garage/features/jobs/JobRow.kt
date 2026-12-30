package com.sankrav.garage.features.jobs

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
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
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant
import java.time.LocalDate
import java.util.Locale

/** What one Job Book row says beyond the job itself, worked out in the workshop's time zone. */
internal data class RowFacts(
    val days: Long?,
    val delayed: Boolean,
    val due: TextValue?,
    val ageingText: TextValue?,
    val opened: TextValue,
) {
    val ageing get() = ageingText != null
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
    val days = WorkshopDates.handoverDays(job.expectedHandover, status, timeZone, now)
    val ageing = seesAgeing && job.isAgeing
    return RowFacts(
        days = days,
        delayed = job.delayReason.isDelay,
        due = job.expectedHandover?.let { dueText(it, (days ?: 0L) < 0L, locale) },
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

@Composable
internal fun JobRow(
    job: JobSummaryDto,
    facts: RowFacts,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val accent = facts.days?.let { toneColors(handoverTone(it)).accent }
    val tint = accent?.copy(alpha = 0.06f)?.compositeOver(scheme.surfaceContainerLowest) ?: scheme.surfaceContainerLowest
    val edge = accent?.copy(alpha = 0.26f) ?: scheme.outlineVariant
    Surface(
        modifier = modifier.fillMaxWidth().selectable(selected = selected, role = Role.Button, onClick = onClick),
        shape = Scale.tile,
        color = if (selected) scheme.primaryContainer else tint,
        border = BorderStroke(Scale.stroke, if (selected) scheme.primary else edge),
    ) {
        Column(Modifier.fillMaxWidth().padding(horizontal = Scale.field, vertical = Scale.sm)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    FlowRow(
                        Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalArrangement = Arrangement.spacedBy(Scale.xs),
                        itemVerticalAlignment = Alignment.CenterVertically,
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                            PlateBadge(job.registrationNumber, Modifier.weight(1f, fill = false))
                            JobNumber(job.jobNumber, MaterialTheme.typography.bodySmall, scheme.onSurfaceVariant)
                        }
                        StatusLabel(status(job.workStatus).resolve(), statusTone(job.workStatus))
                    }
                    VehicleAndCustomer(job)
                }
                CallCustomer(job)
            }
            if (facts.days != null || facts.delayed || facts.ageing) CardFooter(job, facts)
        }
    }
}

@Composable
private fun VehicleAndCustomer(job: JobSummaryDto) {
    FlowRow(
        Modifier.fillMaxWidth().padding(vertical = Scale.xs),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        job.makeModel?.takeIf { it.isNotBlank() }?.let {
            Text(it, style = MaterialTheme.typography.titleSmall)
        }
        PersonLabel(R.drawable.ic_person, job.customerName, R.string.jobs_detail_customer_at_intake)
        job.assignee?.let { PersonLabel(R.drawable.ic_tools, it.displayName, R.string.jobs_detail_assignee) }
    }
}

@Composable
private fun CallCustomer(job: JobSummaryDto) {
    val number = PhoneFormat.dialNumber(job.customerPhone)
    val context = LocalContext.current
    if (number != null) {
        IconButton(
            onClick = {
                try {
                    context.startActivity(Intent(Intent.ACTION_DIAL, Uri.fromParts("tel", number, null)))
                } catch (_: ActivityNotFoundException) {
                    // The full number remains available in Job details on tablets without a dialer.
                }
            },
            modifier = Modifier.size(Scale.target).testTag("call-" + job.id),
        ) {
            Icon(
                painterResource(R.drawable.ic_call),
                stringResource(R.string.ui_count, stringResource(R.string.jobs_call_customer), job.customerName),
                tint = toneColors(Tone.Success).content,
            )
        }
    }
}

@Composable
private fun PersonLabel(
    icon: Int,
    name: String,
    label: Int,
) {
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    val spoken = labelled(stringResource(label), name)
    Row(
        Modifier.clearAndSetSemantics { contentDescription = spoken },
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.xs),
    ) {
        Icon(painterResource(icon), null, Modifier.size(Scale.iconSm), tint = color)
        Text(shortName(name), style = MaterialTheme.typography.bodySmall, color = color)
    }
}

@Composable
private fun CardFooter(
    job: JobSummaryDto,
    facts: RowFacts,
) {
    FlowRow(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        if (facts.days != null || facts.ageing) DeadlineDetails(job.id, facts)
        if (facts.delayed) StatusLabel(delay(job.delayReason).resolve(), Tone.Delay)
    }
}

@Composable
private fun DeadlineDetails(
    id: String,
    facts: RowFacts,
) {
    var open by remember(id) { mutableStateOf(false) }
    val color = toneColors(facts.days?.let(::handoverTone) ?: Tone.Ageing).content
    val label = facts.days?.let { handoverLabel(it) } ?: stringResource(R.string.ui_undated)
    Box {
        Row(
            Modifier.testTag("deadline-$id").clickable { open = true }.heightIn(min = Scale.target),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            Icon(painterResource(R.drawable.ic_schedule), null, Modifier.size(Scale.iconSm), tint = color)
            Text(label, style = MaterialTheme.typography.labelMedium, color = color)
            Icon(painterResource(R.drawable.ic_expand_more), stringResource(R.string.ui_more), Modifier.size(Scale.iconSm), tint = color)
        }
        DropdownMenu(
            expanded = open,
            onDismissRequest = { open = false },
            shape = Scale.corner,
            containerColor = MaterialTheme.colorScheme.surfaceContainerLowest,
        ) {
            Column(Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                facts.due?.let { Text(it.resolve(), style = MaterialTheme.typography.titleSmall, color = color) }
                Text(facts.opened.resolve(), style = MaterialTheme.typography.bodySmall)
                facts.ageingText?.let { StatusLabel(it.resolve(), Tone.Overdue) }
            }
        }
    }
}

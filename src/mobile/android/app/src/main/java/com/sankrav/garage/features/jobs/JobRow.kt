package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant
import java.time.LocalDate
import java.time.format.TextStyle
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

@Composable
internal fun JobRow(
    job: JobSummaryDto,
    facts: RowFacts,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val large = LocalDensity.current.fontScale >= LARGE_TEXT
    Row(
        modifier
            .fillMaxWidth()
            .then(if (selected) Modifier.background(scheme.secondaryContainer) else Modifier)
            .selectable(selected = selected, role = Role.Button, onClick = onClick)
            .padding(horizontal = Scale.gap, vertical = Scale.cardPad),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (!large) DateColumn(job.expectedHandover, facts)
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            if (large) facts.due?.let { Text(it.resolve()) }
            FlowRow(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    PlateFormat.group(job.registrationNumber),
                    style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.padding(end = Scale.sm),
                )
                Text(
                    status(job.workStatus).resolve(),
                    color = toneColors(statusTone(job.workStatus)).content,
                    style = MaterialTheme.typography.labelLarge,
                )
            }
            job.makeModel?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodyLarge) }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(job.customerName, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium, color = scheme.onSurfaceVariant)
                JobNumber(job.jobNumber, NumberType.small, scheme.onSurfaceVariant)
            }
            if (facts.delayed) MetaText(delay(job.delayReason).resolve(), toneColors(Tone.Warning).content)
            facts.ageingText?.let { MetaText(it.resolve(), toneColors(Tone.Danger).content) }
        }
    }
}

@Composable
private fun DateColumn(
    date: LocalDate?,
    facts: RowFacts,
) {
    val color = if (facts.overdue) toneColors(Tone.Danger).content else MaterialTheme.colorScheme.onSurface
    val spoken = facts.due?.resolve()
    Column(
        Modifier
            .width(Scale.target)
            .padding(end = Scale.sm)
            .then(if (spoken != null) Modifier.clearAndSetSemantics { contentDescription = spoken } else Modifier),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(date?.dayOfMonth?.toString() ?: "–", style = MaterialTheme.typography.titleLarge, color = color)
        if (date != null) {
            Text(
                date.month.getDisplayName(TextStyle.SHORT, currentLocale()),
                style = MaterialTheme.typography.bodyMedium,
                color = color,
            )
        }
    }
    VerticalDivider(Modifier.height(Scale.target))
    androidx.compose.foundation.layout
        .Spacer(Modifier.width(Scale.field))
}

@Composable
private fun MetaText(
    text: String,
    color: Color,
) {
    Text(text, style = MaterialTheme.typography.bodySmall, color = color)
}

private const val LARGE_TEXT = 1.5f

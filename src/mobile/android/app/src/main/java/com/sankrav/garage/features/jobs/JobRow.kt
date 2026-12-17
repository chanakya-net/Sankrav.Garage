package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.JobStatus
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

/**
 * One job in the Job Book. The plate leads so staff find the car at arm's length; status sits at the end of the same
 * line. A leading accent marks overdue or ageing jobs, and a softer one delayed jobs. No card: rows sit on the page
 * separated by dividers, and the selected row in two-pane mode takes the secondary container tone.
 */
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
    Column(
        modifier =
            modifier
                .fillMaxWidth()
                .then(if (selected) Modifier.background(scheme.secondaryContainer) else Modifier)
                .drawBehind { if (accent != null) drawRect(accent, size = Size(Scale.accentBar.toPx(), size.height)) }
                .selectable(selected = selected, role = Role.Button, onClick = onClick)
                .padding(start = Scale.gap, end = Scale.gap, top = Scale.field, bottom = Scale.field),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
    ) {
        RowHeading(job)
        CustomerLine(job.customerName, job.makeModel)
        RowMeta(job, facts)
    }
}

/** Plate, job number and status on one line; at large text sizes the status moves under the plate instead of wrapping. */
@Composable
private fun RowHeading(job: JobSummaryDto) {
    val number = @Composable {
        JobNumber(job.jobNumber, NumberType.small, MaterialTheme.colorScheme.onSurfaceVariant)
    }
    val label = @Composable { StatusLabel(status(job.workStatus).resolve(), statusTone(job.workStatus)) }
    if (LocalDensity.current.fontScale >= LARGE_TEXT) {
        FlowRow(
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
            verticalArrangement = Arrangement.spacedBy(Scale.xs),
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            PlateBadge(job.registrationNumber)
            number()
            label()
        }
    } else {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            PlateBadge(job.registrationNumber)
            Box(Modifier.weight(1f)) { number() }
            label()
        }
    }
}

@Composable
private fun CustomerLine(
    name: String,
    vehicle: String?,
) {
    val scheme = MaterialTheme.colorScheme
    val quiet =
        MaterialTheme.typography.bodyLarge
            .toSpanStyle()
            .copy(color = scheme.onSurfaceVariant)
    val line =
        buildAnnotatedString {
            withStyle(SpanStyle(color = scheme.onSurface)) { append(name) }
            if (!vehicle.isNullOrBlank()) {
                append(GAP)
                withStyle(quiet) { append(vehicle) }
            }
        }
    Text(line, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
}

@Composable
private fun RowMeta(
    job: JobSummaryDto,
    facts: RowFacts,
) {
    val scheme = MaterialTheme.colorScheme
    val warn = toneColors(Tone.Warning).content
    val danger = toneColors(Tone.Danger).content
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.field), verticalArrangement = Arrangement.spacedBy(Scale.none)) {
        if (facts.delayed) MetaText(delay(job.delayReason).resolve(), warn)
        facts.ageingText?.let { MetaText(it.resolve(), danger) }
        facts.due?.let { MetaText(it.resolve(), if (facts.overdue) danger else scheme.onSurfaceVariant) }
        val assignee = job.assignee?.displayName ?: TextValue.Resource(R.string.jobs_unassigned).resolve()
        MetaText(assignee, scheme.onSurfaceVariant)
        MetaText(facts.opened.resolve(), scheme.onSurfaceVariant)
    }
}

@Composable
private fun MetaText(
    text: String,
    color: Color,
) {
    Text(text, style = MaterialTheme.typography.bodySmall, color = color)
}

private const val GAP = "  "
private const val LARGE_TEXT = 1.5f

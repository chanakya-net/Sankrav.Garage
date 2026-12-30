package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobEventDto
import com.sankrav.garage.core.text.FormatContext
import com.sankrav.garage.core.text.HistoryChange
import com.sankrav.garage.core.text.HistoryChangeView
import com.sankrav.garage.core.text.HistoryEvent
import com.sankrav.garage.core.text.HistoryEventView
import com.sankrav.garage.core.text.JobEventKind
import com.sankrav.garage.core.text.JobHistoryFormat
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.disclosure
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.util.Locale

/** Adapts the API's events to the shared formatter's plain form. */
internal fun historyEvents(events: List<JobEventDto>): List<HistoryEvent> =
    events.map { event ->
        HistoryEvent(
            id = event.id,
            kind = event.kind.name,
            memberName = event.memberName,
            at = event.at.toString(),
            changes = event.changes.map { HistoryChange(it.field, it.from, it.to) },
        )
    }

/** The audit trail, newest first, in the workshop's time zone. Prices show only to people allowed to see them. */
internal fun historyTimeline(
    events: List<JobEventDto>,
    timeZone: String,
    locale: Locale,
): List<HistoryEventView> = JobHistoryFormat.timeline(historyEvents(events), FormatContext(locale, timeZone, canSeePrices = true))

@Composable
internal fun HistoryTab(
    history: Load<List<JobEventDto>>,
    job: JobDetailDto,
    onRetry: () -> Unit,
) {
    val locale = currentLocale()
    val events = (history as? Load.Ready)?.value
    val days =
        remember(events, job.timeZone, locale) {
            events?.let { historyTimeline(it, job.timeZone, locale).groupBy { event -> event.day } }
        }
    LazyColumn(
        Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surfaceContainerLowest).testTag("history"),
        contentPadding = PaddingValues(horizontal = Scale.gap, vertical = Scale.sm),
    ) {
        when {
            history is Load.Failed -> {
                item(key = "error") {
                    ErrorState(stringResource(history.problem.message), stringResource(R.string.app_retry), onRetry)
                }
            }

            days == null -> {
                item(key = "loading") { HistorySkeleton() }
            }

            days.isEmpty() -> {
                item(key = "empty") { EmptyState(title = stringResource(R.string.jobs_detail_history_empty)) }
            }

            else -> {
                days.entries.forEachIndexed { group, (day, entries) ->
                    item(key = "day-$day") { DayHeader(day, group == 0) }
                    itemsIndexed(entries, key = { _, event -> event.id }) { index, event ->
                        HistoryEntry(event, group == 0 && index == 0, group == days.size - 1 && index == entries.lastIndex)
                    }
                }
            }
        }
    }
}

@Composable
private fun DayHeader(
    day: String,
    first: Boolean,
) {
    val rail = if (first) Modifier else Modifier.timelineRail(first = false, last = false)
    Row(
        Modifier.fillMaxWidth().then(rail).padding(start = Scale.avatar + Scale.sm, top = Scale.sm, bottom = Scale.xs),
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(day, Modifier.semantics { heading() }, style = MaterialTheme.typography.labelLarge)
        HorizontalDivider(Modifier.weight(1f), color = MaterialTheme.colorScheme.outlineVariant)
    }
}

@Composable
private fun HistoryEntry(
    view: HistoryEventView,
    first: Boolean,
    last: Boolean,
) {
    val scheme = MaterialTheme.colorScheme
    val changes = view.changes
    val approval = changes.takeIf { view.kind == JobEventKind.ApprovalRecorded }
    val answer = approval?.firstOrNull { it.label.id == R.string.jobs_fields_approval && !it.hadValue }
    val method = approval?.firstOrNull { it.label.id == R.string.jobs_fields_method && !it.hadValue }
    val assignment =
        changes.singleOrNull()?.takeIf {
            view.kind == JobEventKind.AssignmentChanged && it.label.id == R.string.jobs_fields_assignee && !it.hadValue
        }
    val title = historyTitle(view, answer, assignment)
    val details = changes.filterNot { it === answer || it === method || it === assignment }
    val byline = listOfNotNull(method?.to?.resolve(), view.who?.takeIf { it.isNotBlank() }).joinToString(" · ")
    val expandable = details.isNotEmpty() || byline.isNotEmpty()
    var expanded by rememberSaveable(view.id) { mutableStateOf(false) }
    val toggle = if (expandable) Modifier.historyToggle(view.id, expanded) { expanded = !expanded } else Modifier
    Row(
        Modifier
            .fillMaxWidth()
            .timelineRail(first, last)
            .then(toggle)
            .padding(vertical = Scale.sm),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        EventIcon(view.kind, (answer?.to as? TextValue.Resource)?.id)
        Column(Modifier.weight(1f)) {
            Row(
                modifier = Modifier.heightIn(min = Scale.avatar),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(Scale.sm),
            ) {
                Text(title, Modifier.weight(1f), style = MaterialTheme.typography.titleSmall)
                Text(view.time, style = MaterialTheme.typography.bodySmall, color = scheme.onSurfaceVariant)
                if (expandable) {
                    Icon(
                        painterResource(R.drawable.ic_expand_more),
                        stringResource(R.string.ui_more),
                        Modifier.size(Scale.iconSm).rotate(if (expanded) 180f else 0f),
                    )
                }
            }
            if (expanded) {
                details.forEach { ChangeLine(it, details.size > 1) }
                if (byline.isNotEmpty()) Text(byline, style = MaterialTheme.typography.bodySmall, color = scheme.onSurfaceVariant)
            }
        }
    }
}

private fun Modifier.historyToggle(
    id: String,
    expanded: Boolean,
    toggle: () -> Unit,
): Modifier =
    this
        .testTag("history-expand-$id")
        .clickable(onClick = toggle)
        .disclosure(expanded, toggle)

@Composable
private fun historyTitle(
    view: HistoryEventView,
    answer: HistoryChangeView?,
    assignment: HistoryChangeView?,
): String =
    when {
        answer != null -> answer.to.resolve()
        assignment != null -> stringResource(R.string.jobs_history_assigned_to, assignment.to.resolve())
        else -> view.title.resolve()
    }

@Composable
private fun Modifier.timelineRail(
    first: Boolean,
    last: Boolean,
): Modifier {
    val line = MaterialTheme.colorScheme.outlineVariant
    return drawBehind {
        val x = Scale.avatar.toPx() / 2
        val center = Scale.sm.toPx() + x
        drawLine(line, Offset(x, if (first) center else 0f), Offset(x, if (last) center else size.height), Scale.strokeStrong.toPx())
    }
}

@Composable
private fun EventIcon(
    kind: JobEventKind?,
    decision: Int?,
) {
    val (icon, tone) =
        when (kind) {
            JobEventKind.ApprovalRecorded -> decisionIcon(decision)
            JobEventKind.StatusChanged -> R.drawable.ic_refresh_work to Tone.Info
            JobEventKind.DelayReasonChanged -> R.drawable.ic_schedule to Tone.Warning
            JobEventKind.AssignmentChanged, JobEventKind.CustomerChanged -> R.drawable.ic_person to Tone.InProgress
            JobEventKind.LineAdded -> R.drawable.ic_add to Tone.Info
            JobEventKind.LineRemoved, JobEventKind.PhotoRemoved -> R.drawable.ic_close to Tone.Danger
            JobEventKind.NoteAdded, JobEventKind.CustomerMessageRequested -> R.drawable.ic_chat to Tone.Info
            JobEventKind.PhotoAdded -> R.drawable.ic_photo_camera to Tone.Info
            JobEventKind.EstimateCreated -> R.drawable.ic_document_pdf to Tone.Info
            JobEventKind.JobCompleted, JobEventKind.JobDelivered -> R.drawable.ic_check to Tone.Success
            JobEventKind.Opened -> R.drawable.ic_car to Tone.Neutral
            JobEventKind.ApprovalEmailFailed, JobEventKind.DocumentCodeEmailFailed -> R.drawable.ic_warning to Tone.Danger
            null -> R.drawable.ic_work_info to Tone.Neutral
            JobEventKind.WorkRecorded -> R.drawable.ic_tools to Tone.Info
            JobEventKind.WorkCorrected, JobEventKind.IntakeChanged, JobEventKind.LineChanged -> R.drawable.ic_work_edit to Tone.Info
            else -> R.drawable.ic_document_share to Tone.Neutral
        }
    val colors = toneColors(tone)
    Box(Modifier.size(Scale.avatar).background(colors.container, Scale.pill), contentAlignment = Alignment.Center) {
        Icon(painterResource(icon), null, Modifier.size(Scale.icon), tint = colors.content)
    }
}

private fun decisionIcon(decision: Int?) =
    when (decision) {
        R.string.work_decision_declined -> R.drawable.ic_close to Tone.Danger
        R.string.work_decision_approved -> R.drawable.ic_check to Tone.Success
        else -> R.drawable.ic_done to Tone.Warning
    }

private val impliedLabels =
    setOf(
        R.string.jobs_fields_work_status,
        R.string.jobs_fields_delay_reason,
        R.string.jobs_fields_assignee,
        R.string.jobs_fields_line,
        R.string.jobs_fields_estimate,
        R.string.jobs_fields_approval_request,
    )

@Composable
private fun ChangeLine(
    change: HistoryChangeView,
    showLabel: Boolean,
) {
    val before = if (change.hadValue && !change.redacted) change.from.resolve() + " → " else ""
    val label = if (showLabel || change.label.id !in impliedLabels) change.label.resolve() + " · " else ""
    Text(label + before + change.to.resolve(), style = MaterialTheme.typography.bodyMedium)
}

@Composable
private fun HistorySkeleton() {
    val block = MaterialTheme.colorScheme.surfaceContainerHigh
    val label = stringResource(R.string.app_loading)
    Column(Modifier.fillMaxWidth().clearAndSetSemantics { contentDescription = label }) {
        repeat(SKELETON_ENTRIES) { index ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            Column(
                Modifier.fillMaxWidth().padding(vertical = Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
            ) {
                Box(Modifier.fillMaxWidth(TITLE_FRACTION).height(Scale.skeletonTitle).background(block, Scale.skeleton))
                Box(Modifier.fillMaxWidth(LINE_FRACTION).height(Scale.skeletonLine).background(block, Scale.skeleton))
            }
        }
    }
}

private const val SKELETON_ENTRIES = 4
private const val TITLE_FRACTION = 0.6f
private const val LINE_FRACTION = 0.4f

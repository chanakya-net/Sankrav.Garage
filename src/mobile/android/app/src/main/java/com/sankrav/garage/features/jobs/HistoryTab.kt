package com.sankrav.garage.features.jobs

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.style.TextDecoration
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobEventDto
import com.sankrav.garage.core.text.FormatContext
import com.sankrav.garage.core.text.HistoryChange
import com.sankrav.garage.core.text.HistoryChangeView
import com.sankrav.garage.core.text.HistoryEvent
import com.sankrav.garage.core.text.HistoryEventView
import com.sankrav.garage.core.text.JobHistoryFormat
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.theme.Scale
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
    val views =
        remember(events, job.timeZone, locale) { events?.let { historyTimeline(it, job.timeZone, locale) } }
    LazyColumn(
        Modifier.fillMaxSize().testTag("history"),
        contentPadding = PaddingValues(Scale.gap),
        verticalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        when {
            history is Load.Failed -> {
                item(key = "error") {
                    ErrorState(stringResource(history.problem.message), stringResource(R.string.app_retry), onRetry)
                }
            }

            views == null -> {
                item(key = "loading") { HistorySkeleton() }
            }

            views.isEmpty() -> {
                item(key = "empty") { EmptyState(title = stringResource(R.string.jobs_detail_history_empty)) }
            }

            else -> {
                item(key = "zone") { ZoneNote(job.timeZone, locale) }
                items(views, key = { it.id }) { view -> HistoryEntry(view) }
            }
        }
    }
}

@Composable
private fun HistoryEntry(view: HistoryEventView) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Row(
            Modifier.fillMaxWidth().padding(Scale.cardPad),
            horizontalArrangement = Arrangement.spacedBy(Scale.field),
            verticalAlignment = Alignment.Top,
        ) {
            Box(Modifier.padding(top = Scale.sm).size(Scale.dot).background(scheme.primary, Scale.pill))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(view.title.resolve(), style = MaterialTheme.typography.titleSmall, color = scheme.onSurface)
                val who = view.who
                Text(
                    if (who.isNullOrBlank()) view.whenText else stringResource(R.string.jobs_detail_by_at, who, view.whenText),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
                view.changes.forEach { ChangeLine(it) }
            }
        }
    }
}

/** Times below are in the workshop zone; it is named once, quietly, instead of on every entry. */
@Composable
private fun ZoneNote(
    timeZone: String,
    locale: Locale,
) {
    Text(
        stringResource(R.string.jobs_history_times_in, WorkshopDates.zoneName(timeZone, locale)),
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun ChangeLine(change: HistoryChangeView) {
    val label = change.label.resolve()
    val from = change.from.resolve()
    val to = change.to.resolve()
    Column(Modifier.padding(top = Scale.xs).clearAndSetSemantics { contentDescription = label + LABEL_GAP + to }) {
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            if (!change.redacted && change.hadValue) {
                Text(
                    from,
                    style = MaterialTheme.typography.bodyMedium.copy(textDecoration = TextDecoration.LineThrough),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            Text(to, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurface)
        }
    }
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
private const val LABEL_GAP = ": "

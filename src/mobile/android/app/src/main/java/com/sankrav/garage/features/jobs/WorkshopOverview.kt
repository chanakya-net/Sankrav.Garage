package com.sankrav.garage.features.jobs

import androidx.annotation.DrawableRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.disclosure
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

internal data class JobCounts(
    val active: Int,
    val inProgress: Int,
    val waitingParts: Int,
    val complete: Int,
)

internal val JobSummaryDto.activeWork: Boolean
    get() = workStatus == JobWorkStatus.Open || workStatus == JobWorkStatus.InProgress

/** Waiting for parts is a delay on an active job, not a separate work status. */
internal val JobSummaryDto.waitingForParts: Boolean
    get() = activeWork && delayReason == JobDelayReason.WaitingForParts

internal fun JobBookDto.counts(): JobCounts {
    val active = jobs.filter { it.activeWork }
    return JobCounts(
        active.size,
        active.count { it.workStatus == JobWorkStatus.InProgress },
        active.count { it.waitingForParts },
        jobs.count { it.workStatus == JobWorkStatus.WorkComplete },
    )
}

@Composable
internal fun WorkshopOverview(
    timeZone: String,
    counts: JobCounts,
    mechanic: Boolean,
    selected: StatusFilter,
    onFilter: (StatusFilter) -> Unit,
) {
    var expanded by rememberSaveable { mutableStateOf(true) }
    val day = WorkshopDates.today(timeZone, Instant.now())
    Column(Modifier.fillMaxWidth().testTag("workshop-overview"), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Row(
            Modifier
                .fillMaxWidth()
                .heightIn(min = Scale.target)
                .testTag("overview-toggle")
                .clickable { expanded = !expanded }
                .disclosure(expanded) { expanded = !expanded },
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            Text(
                stringResource(if (mechanic) R.string.dashboard_your_jobs else R.string.dashboard_overview),
                Modifier.weight(1f).semantics { heading() },
                style = MaterialTheme.typography.titleMedium,
            )
            Text(
                WorkshopDates.formatDate(day, currentLocale()),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Icon(
                painterResource(R.drawable.ic_expand_more),
                null,
                Modifier.size(Scale.icon).rotate(if (expanded) 180f else 0f),
            )
        }
        if (!expanded) return@Column
        val tiles =
            listOf(
                Metric(StatusFilter.Active, R.drawable.ic_tools, Tone.Neutral, counts.active),
                Metric(StatusFilter.Only(JobWorkStatus.InProgress), R.drawable.ic_schedule, Tone.Info, counts.inProgress),
                Metric(StatusFilter.WaitingParts, R.drawable.ic_parts, Tone.Delay, counts.waitingParts),
                Metric(StatusFilter.Only(JobWorkStatus.WorkComplete), R.drawable.ic_done, Tone.Success, counts.complete),
            )
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            val width = maxWidth / LocalDensity.current.fontScale
            val columns =
                when {
                    width >= Scale.expandedWidth -> tiles.size
                    width >= Scale.compact -> 2
                    else -> 1
                }
            Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                tiles.chunked(columns).forEach { metrics ->
                    Row(Modifier.fillMaxWidth().height(IntrinsicSize.Min), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                        metrics.forEach { metric ->
                            MetricTile(metric, selected == metric.filter, onFilter, Modifier.weight(1f).fillMaxHeight())
                        }
                    }
                }
            }
        }
    }
}

private data class Metric(
    val filter: StatusFilter,
    @param:DrawableRes val icon: Int,
    val tone: Tone,
    val count: Int,
)

@Composable
private fun MetricTile(
    metric: Metric,
    selected: Boolean,
    onFilter: (StatusFilter) -> Unit,
    modifier: Modifier,
) {
    val colors = toneColors(metric.tone)
    Surface(
        selected = selected,
        onClick = { onFilter(metric.filter) },
        modifier = modifier,
        shape = Scale.corner,
        color = colors.container,
        contentColor = colors.content,
        border =
            if (selected) {
                BorderStroke(
                    Scale.strokeStrong,
                    colors.accent,
                )
            } else {
                BorderStroke(Scale.stroke, colors.accent.copy(alpha = TILE_BORDER_ALPHA))
            },
    ) {
        Row(
            Modifier.heightIn(min = Scale.badge).padding(horizontal = Scale.sm, vertical = Scale.xs),
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(painterResource(metric.icon), null, Modifier.size(Scale.iconSm))
            Text(filterLabel(metric.filter), Modifier.weight(1f), style = MaterialTheme.typography.labelMedium)
            Text(metric.count.toString(), style = NumberType.body)
        }
    }
}

private const val TILE_BORDER_ALPHA = 0.35f

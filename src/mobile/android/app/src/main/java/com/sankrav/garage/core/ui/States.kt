package com.sankrav.garage.core.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

/**
 * A full-width notice on its tone (usually [Tone.Info], [Tone.Warning] or [Tone.Danger]) with an optional action.
 * Danger notices are announced as soon as they appear.
 */
@Composable
internal fun NoticeBanner(
    message: String,
    tone: Tone,
    modifier: Modifier = Modifier,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
    announce: Boolean = true,
) {
    val colors = toneColors(tone)
    val mode = if (tone == Tone.Danger) LiveRegionMode.Assertive else LiveRegionMode.Polite
    val live = if (announce) Modifier.semantics { liveRegion = mode } else Modifier
    Surface(
        modifier = modifier.fillMaxWidth().then(live),
        shape = Scale.corner,
        color = colors.container,
        contentColor = colors.content,
    ) {
        FlowRow(
            modifier = Modifier.padding(start = Scale.gap, end = Scale.xs, top = Scale.xs, bottom = Scale.xs),
            itemVerticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text(
                text = message,
                modifier = Modifier.padding(vertical = Scale.sm).padding(end = Scale.field),
                style = MaterialTheme.typography.bodyMedium,
                color = colors.content,
            )
            if (actionLabel != null && onAction != null) {
                TextButton(onClick = onAction, enabled = !LocalBusy.current) {
                    Text(actionLabel, style = MaterialTheme.typography.labelLarge, color = colors.content)
                }
            }
        }
    }
}

/** A truthful empty list: what is missing and, when there is one, the action that changes it. */
@Composable
internal fun EmptyState(
    title: String,
    modifier: Modifier = Modifier,
    body: String? = null,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
) {
    StateMessage(title, body, modifier) {
        if (actionLabel != null && onAction != null) {
            FilledTonalButton(onClick = onAction, enabled = !LocalBusy.current) { Text(actionLabel) }
        }
    }
}

/** A failed load, never shown as an empty list. Says what failed and offers retry. */
@Composable
internal fun ErrorState(
    title: String,
    retryLabel: String,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    body: String? = null,
) {
    StateMessage(title, body, modifier.semantics { liveRegion = LiveRegionMode.Polite }) {
        FilledTonalButton(onClick = onRetry, enabled = !LocalBusy.current) { Text(retryLabel) }
    }
}

@Composable
private fun StateMessage(
    title: String,
    body: String?,
    modifier: Modifier,
    action: @Composable () -> Unit,
) {
    Column(
        modifier = modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.section),
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Text(title, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onSurface)
        if (body != null) {
            Text(body, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Box(Modifier.padding(top = Scale.sm)) { action() }
    }
}

/**
 * Placeholder rows shaped like job rows (plate, title line, meta line) while the first page loads. Static, so it never
 * competes with real motion; [label] is announced once for the whole block.
 */
@Composable
internal fun ListSkeleton(
    label: String,
    modifier: Modifier = Modifier,
    rows: Int = SKELETON_ROWS,
) {
    val block = MaterialTheme.colorScheme.surfaceContainerHigh
    Column(modifier.fillMaxWidth().clearAndSetSemantics { contentDescription = label }) {
        repeat(rows) { index ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            Column(
                Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
            ) {
                Box(Modifier.size(Scale.skeletonPlateWidth, Scale.skeletonPlateHeight).background(block, Scale.plate))
                Box(Modifier.fillMaxWidth(LINE_FRACTION).height(Scale.skeletonLine).background(block, Scale.skeleton))
                Box(Modifier.width(Scale.skeletonPlateWidth).height(Scale.skeletonLine).background(block, Scale.skeleton))
            }
        }
    }
}

private const val SKELETON_ROWS = 6
private const val LINE_FRACTION = 0.7f

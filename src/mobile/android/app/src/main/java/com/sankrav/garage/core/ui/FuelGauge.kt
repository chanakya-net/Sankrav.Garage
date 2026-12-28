package com.sankrav.garage.core.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.LayoutDirection
import com.sankrav.garage.theme.FUEL_STEPS
import com.sankrav.garage.theme.Scale
import kotlin.math.roundToInt

/**
 * Text for the fuel gauge. [describe] turns a level (0 to 8, or null when not recorded) into words such as
 * "Half" or "Not recorded"; it is shown beside the title and announced as the slider state.
 */
internal data class FuelGaugeText(
    val title: String,
    val clear: String,
    val describe: (Int?) -> String,
)

/** Maps a horizontal position on the track to a level from 0 (empty, left edge) to 8 (full, right edge). */
internal fun fuelLevelAt(
    x: Float,
    width: Float,
    rtl: Boolean = false,
): Int {
    if (width <= 0f) return 0
    val fraction = (x / width).coerceIn(0f, 1f)
    val level = ((if (rtl) 1f - fraction else fraction) * FUEL_STEPS).roundToInt()
    return level.coerceIn(0, FUEL_STEPS)
}

/**
 * Fuel recorded in eighths. Tap or drag along the track; each step gives a haptic tick. Screen readers get a slider
 * with nine stops. [level] null means not recorded; Clear sets it back to null.
 */
@Composable
internal fun FuelGauge(
    level: Int?,
    onLevelChange: (Int?) -> Unit,
    text: FuelGaugeText,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val active = enabled && !LocalBusy.current
    val haptics = LocalHapticFeedback.current
    val current by rememberUpdatedState(level)
    val change by rememberUpdatedState(onLevelChange)
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val step = { next: Int ->
        if (next != current) {
            haptics.performHapticFeedback(HapticFeedbackType.SegmentTick)
            change(next)
        }
    }
    Column(modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            Text(text.title, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurface)
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text.describe(level),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                if (level != null) {
                    TextButton(onClick = { change(null) }, enabled = active) { Text(text.clear) }
                }
            }
        }
        Box(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .heightIn(min = Scale.target)
                    .semantics {
                        contentDescription = text.title
                        stateDescription = text.describe(level)
                        progressBarRangeInfo = ProgressBarRangeInfo((level ?: 0).toFloat(), 0f..FUEL_STEPS.toFloat(), FUEL_STEPS - 1)
                        if (active) {
                            setProgress { target ->
                                step(target.roundToInt().coerceIn(0, FUEL_STEPS))
                                true
                            }
                        } else {
                            disabled()
                        }
                    }.then(if (active) Modifier.fuelInput(rtl, step) else Modifier),
            contentAlignment = Alignment.Center,
        ) {
            FuelSegments(level, Scale.fuelSegment)
        }
    }
}

private fun Modifier.fuelInput(
    rtl: Boolean,
    step: (Int) -> Unit,
): Modifier =
    pointerInput(rtl) {
        detectTapGestures { offset -> step(fuelLevelAt(offset.x, size.width.toFloat(), rtl)) }
    }.pointerInput(rtl) {
        detectHorizontalDragGestures { change, _ ->
            change.consume()
            step(fuelLevelAt(change.position.x, size.width.toFloat(), rtl))
        }
    }

/** Read-only gauge for detail screens. [description] is the level in words for screen readers. */
@Composable
internal fun FuelReading(
    level: Int?,
    description: String,
    modifier: Modifier = Modifier,
) {
    Box(modifier.fillMaxWidth().clearAndSetSemantics { contentDescription = description }) {
        FuelSegments(level, Scale.fuelSegmentReadOnly)
    }
}

@Composable
private fun FuelSegments(
    level: Int?,
    height: Dp,
) {
    val scheme = MaterialTheme.colorScheme
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.fuelGap)) {
        repeat(FUEL_STEPS) { index ->
            val filled = level != null && index < level
            Box(
                Modifier
                    .weight(1f)
                    .height(height)
                    .background(if (filled) scheme.primary else scheme.surfaceContainerHighest, Scale.skeleton),
            )
        }
    }
}

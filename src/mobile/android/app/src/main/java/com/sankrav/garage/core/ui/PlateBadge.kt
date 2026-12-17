package com.sankrav.garage.core.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.style.TextAlign
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.PlateColors
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

internal enum class PlateSize {
    Compact,
    Large,
}

/**
 * The registration plate that leads every job row and header, grouped by [PlateFormat.group] as people read it.
 * White face and dark characters in every palette and mode, like the plate on the car. Groups break onto a second
 * line rather than clip at large text sizes.
 *
 * @param description what screen readers say; defaults to the plate text.
 */
@Composable
internal fun PlateBadge(
    registration: String,
    modifier: Modifier = Modifier,
    size: PlateSize = PlateSize.Compact,
    description: String? = null,
) {
    val text = PlateFormat.group(registration)
    val large = size == PlateSize.Large
    Surface(
        modifier = modifier.clearAndSetSemantics { contentDescription = description ?: text },
        shape = Scale.plate,
        color = PlateColors.face,
        contentColor = PlateColors.ink,
        border = BorderStroke(Scale.plateEdge, PlateColors.ink),
    ) {
        Text(
            text = text,
            modifier =
                Modifier.padding(
                    horizontal = if (large) Scale.plateLargePadH else Scale.plateCompactPadH,
                    vertical = if (large) Scale.plateLargePadV else Scale.plateCompactPadV,
                ),
            style = if (large) NumberType.plate else NumberType.plateCompact,
            color = PlateColors.ink,
            textAlign = TextAlign.Center,
        )
    }
}

/** A job status, delay or warning in words, on its semantic tone. */
@Composable
internal fun StatusLabel(
    text: String,
    tone: Tone,
    modifier: Modifier = Modifier,
) {
    val colors = toneColors(tone)
    Surface(modifier = modifier, shape = Scale.chip, color = colors.container, contentColor = colors.content) {
        Text(
            text = text,
            modifier = Modifier.padding(horizontal = Scale.sm, vertical = Scale.pillPad),
            style = MaterialTheme.typography.labelMedium,
            color = colors.content,
        )
    }
}

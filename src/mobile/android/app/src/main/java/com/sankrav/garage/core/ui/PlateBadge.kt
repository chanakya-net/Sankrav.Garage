package com.sankrav.garage.core.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.style.TextAlign
import com.sankrav.garage.R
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
 * The Indian HSRP registration plate that leads every job card and header, grouped by [PlateFormat.group] as people
 * read it. Keeps a white face, dark ink and royal-blue IND strip in every palette and mode, like the plate on the car.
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
        Row(
            modifier = Modifier.height(IntrinsicSize.Min),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier =
                    Modifier
                        .widthIn(min = if (large) Scale.plateIndLarge else Scale.plateIndCompact)
                        .fillMaxHeight()
                        .background(PlateColors.indBand)
                        .padding(horizontal = Scale.pillPad, vertical = Scale.pillPad),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(Scale.pillPad, Alignment.CenterVertically),
            ) {
                Box(Modifier.size(Scale.plateChakra).border(Scale.stroke, PlateColors.indInk, Scale.pill))
                Text(
                    text = stringResource(R.string.ui_plate_ind),
                    style = NumberType.plateInd,
                    color = PlateColors.indInk,
                    maxLines = 1,
                )
            }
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
}

/** A job status, delay or warning pill on its semantic tone. */
@Composable
internal fun StatusLabel(
    text: String,
    tone: Tone,
    modifier: Modifier = Modifier,
) {
    val colors = toneColors(tone)
    Surface(modifier = modifier, shape = Scale.pill, color = colors.container, contentColor = colors.content) {
        Text(
            text = text,
            modifier = Modifier.padding(horizontal = Scale.field, vertical = Scale.xs),
            style = MaterialTheme.typography.labelMedium,
            color = colors.content,
        )
    }
}

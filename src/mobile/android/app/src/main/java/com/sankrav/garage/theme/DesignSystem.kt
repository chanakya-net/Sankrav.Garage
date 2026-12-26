package com.sankrav.garage.theme

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

private const val AUTH_WASH_ALPHA = 0.55f
private const val AUTH_WASH_STOP = 0.45f

/** Soft warm gradient wash at the top of pre-shell auth surfaces that blends into the page background. */
@Composable
internal fun authBackdropBrush(): Brush {
    val scheme = MaterialTheme.colorScheme
    return Brush.verticalGradient(
        0f to scheme.primaryContainer.copy(alpha = AUTH_WASH_ALPHA),
        AUTH_WASH_STOP to scheme.background,
        1f to scheme.background,
    )
}

/** Palette preview in preferences: the palette's primary on its page colour. */
@Composable
internal fun ColorSwatch(
    primary: Color,
    surface: Color,
    modifier: Modifier = Modifier,
) {
    val edge = LocalBrand.current.borderStrong
    Row(
        modifier = modifier,
        horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier
                .size(Scale.swatch)
                .background(primary, Scale.pill)
                .border(Scale.stroke, edge, Scale.pill),
        )
        Box(
            Modifier
                .size(Scale.swatch)
                .background(surface, Scale.pill)
                .border(Scale.stroke, edge, Scale.pill),
        )
    }
}

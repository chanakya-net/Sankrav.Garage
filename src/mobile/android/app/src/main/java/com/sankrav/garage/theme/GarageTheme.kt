package com.sankrav.garage.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.unit.dp

internal val LocalBrand = staticCompositionLocalOf { WebTokens.resolve(WebTokens.palettes.keys.first(), false) }

private const val INDICATOR_TINT = 0.1f
private const val HIGHEST_TINT = 0.05f

/** Resolves whether the appearance renders dark, following the system when asked to. */
@Composable
internal fun Appearance.isDark(): Boolean =
    when (mode) {
        Brightness.System -> isSystemInDarkTheme()
        Brightness.Light -> false
        Brightness.Dark -> true
    }

@Composable
internal fun GarageTheme(
    appearance: Appearance = Appearance(),
    content: @Composable () -> Unit,
) {
    val dark = appearance.isDark()
    val colors = WebTokens.resolve(appearance.palette, dark)
    val roles = remember(appearance.palette, dark) { garageColorScheme(appearance.palette, dark) }
    CompositionLocalProvider(LocalBrand provides colors) {
        MaterialTheme(colorScheme = roles, typography = GarageTypography, shapes = garageShapes, content = content)
    }
}

private val garageShapes =
    Shapes(
        extraSmall = RoundedCornerShape(WebTokens.radiusXs.dp),
        small = Scale.chip,
        medium = Scale.corner,
        large = Scale.tile,
        extraLarge = Scale.card,
    )

/** Surface containers ordered lowest to highest; tone rises away from the page in both modes. */
internal data class SurfaceLevels(
    val lowest: Color,
    val low: Color,
    val container: Color,
    val high: Color,
    val highest: Color,
)

internal fun surfaceLevels(
    colors: WebColors,
    dark: Boolean,
): SurfaceLevels {
    val page = colors.bg
    val cards = listOf(colors.surface, colors.surface2).sortedBy { it.luminance() }
    return if (dark) {
        SurfaceLevels(page, cards[0], cards[1], colors.surface3, lerp(colors.surface3, colors.ink, HIGHEST_TINT))
    } else {
        val low = lerp(page, colors.surface2, 0.5f)
        SurfaceLevels(colors.surface, low, colors.surface2, colors.surface3, lerp(colors.surface3, colors.ink, HIGHEST_TINT))
    }
}

/** Picks the page ink or the page colour, whichever reads better on [background]. */
internal fun WebColors.readableOn(background: Color): Color = if (contrast(ink, background) >= contrast(bg, background)) ink else bg

/** Maps the web palette onto every Material 3 role stock components read. */
internal fun garageColorScheme(
    palette: String,
    dark: Boolean,
): ColorScheme {
    val c = WebTokens.resolve(palette, dark)
    val opposite = WebTokens.resolve(palette, !dark)
    val levels = surfaceLevels(c, dark)
    val primarySoft = c.primarySoft.compositeOver(c.surface)
    val indicator = lerp(primarySoft, c.primary, INDICATOR_TINT)
    val info = c.infoBg.compositeOver(c.surface)
    val base = if (dark) darkColorScheme() else lightColorScheme()
    return base.copy(
        primary = c.primary,
        onPrimary = c.primaryFg,
        primaryContainer = primarySoft,
        onPrimaryContainer = c.primaryInk,
        inversePrimary = opposite.primary,
        secondary = c.primaryInk,
        onSecondary = c.readableOn(c.primaryInk),
        secondaryContainer = indicator,
        onSecondaryContainer = c.primaryInk,
        tertiary = c.info,
        onTertiary = c.readableOn(c.info),
        tertiaryContainer = info,
        onTertiaryContainer = c.infoFg,
        background = c.bg,
        onBackground = c.ink,
        surface = c.bg,
        onSurface = c.ink,
        surfaceVariant = c.surface2,
        onSurfaceVariant = c.ink2,
        surfaceTint = c.primary,
        inverseSurface = c.ink,
        inverseOnSurface = c.bg,
        error = c.danger,
        onError = c.dangerOnSolid,
        errorContainer = c.dangerBg.compositeOver(c.surface),
        onErrorContainer = c.dangerFg,
        outline = c.muted,
        outlineVariant = c.border,
        surfaceBright = if (dark) levels.highest else levels.lowest,
        surfaceDim = if (dark) c.bg else levels.highest,
        surfaceContainerLowest = levels.lowest,
        surfaceContainerLow = levels.low,
        surfaceContainer = levels.container,
        surfaceContainerHigh = levels.high,
        surfaceContainerHighest = levels.highest,
    )
}

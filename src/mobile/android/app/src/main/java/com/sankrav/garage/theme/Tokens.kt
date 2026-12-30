package com.sankrav.garage.theme

import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Typography
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontVariation
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sankrav.garage.R

/** Every measure feature code needs. Feature code consumes these instead of dp literals. */
internal object Scale {
    val none = 0.dp
    val stroke = 1.dp
    val strokeStrong = 1.5.dp
    val divider = 1.dp
    val xs = 4.dp
    val pillPad = 3.dp
    val sm = 8.dp
    val field = 12.dp
    val cardPad = 14.dp
    val gap = 16.dp
    val gutter = 20.dp
    val section = 24.dp
    val wide = 32.dp
    val swatch = 14.dp
    val segmentHeight = 36.dp
    val railSlim = 76.dp
    val railSlimWide = 88.dp
    val iconSm = 16.dp
    val icon = 20.dp
    val iconLg = 24.dp
    val badge = 40.dp
    val symbol = 40.dp
    val authEmblem = 56.dp
    val target = 48.dp
    val control = 52.dp
    val hero = 112.dp
    val railWidth = 224.dp
    val railWide = 264.dp
    val compact = 320.dp
    val form = 472.dp
    val twoColumnMin = 560.dp
    val mediumBreakpoint = 600.dp
    val expandedForm = 760.dp
    val short = 420.dp

    /** Accent bar at the leading edge of overdue, ageing or delayed rows. */
    val accentBar = 4.dp

    /** Fuel gauge: segment height inside a 48 dp target and the gap between segments. */
    val fuelSegment = 16.dp
    val fuelSegmentReadOnly = 10.dp
    val compactFuelWidth = 80.dp
    val fuelGap = 4.dp

    /** Indian registration plate (HSRP). */
    val plateEdge = 1.5.dp
    val plateCompactPadH = 8.dp
    val plateCompactPadV = 3.dp
    val plateLargePadH = 12.dp
    val plateLargePadV = 6.dp
    val plateIndCompact = 18.dp
    val plateIndLarge = 22.dp
    val plateChakra = 5.dp

    /** Progress bars, indicators and avatars. */
    val progressHeight = 7.dp
    val dot = 8.dp
    val avatar = 36.dp
    val chipHeight = 36.dp
    val fabPadding = 88.dp

    /** Bottom sheets: content padding, bottom breathing room and the widest a sheet grows. */
    val sheetPad = 24.dp
    val sheetBottom = 32.dp
    val sheetMaxWidth = 640.dp

    /** Skeleton placeholders whose shape is known before data arrives. */
    val skeletonLine = 14.dp
    val skeletonTitle = 20.dp
    val skeletonPlateWidth = 112.dp
    val skeletonPlateHeight = 30.dp

    /** Adaptive layout (SPEC 2.2). */
    val hingeClearance = 8.dp
    val regionMin = 320.dp
    val heightMin = 420.dp
    val expandedWidth = 840.dp
    val navRail = 80.dp
    val navBar = 80.dp
    val listPaneMin = 360.dp
    val listPaneMax = 420.dp
    val detailPaneMin = 320.dp

    val pill = CircleShape
    val chip = RoundedCornerShape(WebTokens.radiusSm.dp)
    val corner = RoundedCornerShape(WebTokens.radiusMd.dp)
    val tile = RoundedCornerShape(WebTokens.radiusLg.dp)
    val card = RoundedCornerShape(WebTokens.radiusXl.dp)
    val dialog = RoundedCornerShape(28.dp)
    val plate = RoundedCornerShape(5.dp)
    val skeleton = RoundedCornerShape(WebTokens.radiusXs.dp)
}

/** Above this font scale every adaptive layout collapses to one region (SPEC 2.2). */
internal const val MAX_SPLIT_FONT_SCALE = 1.65f

/** Fuel is recorded in eighths: 0 is empty, 8 is full. */
internal const val FUEL_STEPS = 8

/** Registration plates keep a white face, dark ink and royal-blue IND strip in every palette and mode. */
internal object PlateColors {
    val face = Color(0xFFFFFFFF)
    val ink = Color(0xFF0F172A)
    val indBand = Color(0xFF1449B8)
    val indInk = Color(0xFFFFFFFF)
}

/** Damage marks lie on photos, not on app surfaces, so they look the same in every palette and mode. */
internal object MarkColors {
    val line = Color(0xFFFF0000)
    val edge = Color(0xFFFFFFFF)
}

private fun family(
    font: Int,
    vararg weights: FontWeight,
) = FontFamily(
    weights.map { weight ->
        Font(font, weight, variationSettings = FontVariation.Settings(FontVariation.weight(weight.weight)))
    },
)

private val displayFont = family(R.font.plus_jakarta_sans, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold)
private val bodyFont = family(R.font.ibm_plex_sans, FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold)

private const val TABULAR = "tnum"

private fun title(
    size: Int,
    height: Int,
) = TextStyle(fontFamily = displayFont, fontWeight = FontWeight.Bold, fontSize = size.sp, lineHeight = height.sp)

private fun copy(
    size: Int,
    height: Int,
    weight: FontWeight = FontWeight.Normal,
) = TextStyle(fontFamily = bodyFont, fontWeight = weight, fontSize = size.sp, lineHeight = height.sp)

internal val GarageTypography =
    Typography(
        displayLarge = title(46, 58),
        displayMedium = title(40, 52),
        displaySmall = title(34, 46),
        headlineLarge = title(30, 40),
        headlineMedium = title(26, 36),
        headlineSmall = title(22, 32),
        titleLarge = title(21, 30),
        titleMedium = title(18, 26),
        titleSmall = title(16, 24),
        bodyLarge = copy(17, 26),
        bodyMedium = copy(16, 24),
        bodySmall = copy(14, 22),
        labelLarge = copy(16, 24, FontWeight.SemiBold),
        labelMedium = copy(14, 21, FontWeight.Medium),
        labelSmall = copy(13, 20, FontWeight.Medium),
    )

/**
 * Number and plate styles. Amounts, quantities, job numbers and odometer readings use tabular figures so columns
 * line up without a third typeface.
 */
internal object NumberType {
    val hero = title(30, 38).copy(fontFeatureSettings = TABULAR)
    val large = title(22, 30).copy(fontFeatureSettings = TABULAR)
    val title = title(18, 26).copy(fontFeatureSettings = TABULAR)
    val body = copy(17, 26, FontWeight.Medium).copy(fontFeatureSettings = TABULAR)
    val small = copy(14, 22, FontWeight.Medium).copy(fontFeatureSettings = TABULAR)
    val plate = title(20, 26).copy(fontFeatureSettings = TABULAR, letterSpacing = 0.6.sp)
    val plateCompact = title(15, 20).copy(fontFeatureSettings = TABULAR, letterSpacing = 0.4.sp)
    val plateInd = title(8, 9).copy(letterSpacing = 0.2.sp)
}

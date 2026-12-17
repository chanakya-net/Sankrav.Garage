package com.sankrav.garage.theme

import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.graphics.luminance

/** Semantic tones for statuses, delays, warnings and banners. */
internal enum class Tone {
    Neutral,
    Open,
    InProgress,
    WorkComplete,
    Delivered,
    Cancelled,
    Delay,
    Overdue,
    Ageing,
    Info,
    Success,
    Warning,
    Danger,
}

/**
 * [container] and [content] form a text pair (at least 4.5:1). [accent] is a non-text mark such as the leading bar
 * on a job row (at least 3:1 against the page and surface).
 */
@Immutable
internal data class ToneColors(
    val container: Color,
    val content: Color,
    val accent: Color,
)

internal fun WebColors.tone(tone: Tone): ToneColors {
    fun pair(
        container: Color,
        content: Color,
        accent: Color,
    ) = ToneColors(container.compositeOver(surface), content, accent)
    return when (tone) {
        Tone.Neutral, Tone.Delivered -> pair(surface3, ink2, muted)
        Tone.Cancelled -> pair(surface2, mutedOnSurface2, muted)
        Tone.Open, Tone.Info -> pair(infoBg, infoFg, info)
        Tone.InProgress -> pair(primarySoft, primaryInk, primary)
        Tone.WorkComplete, Tone.Success -> pair(successBg, successFg, success)
        Tone.Delay, Tone.Ageing, Tone.Warning -> pair(warnBg, warnFg, warn)
        Tone.Overdue, Tone.Danger -> pair(dangerBg, dangerFg, danger)
    }
}

@Composable
@ReadOnlyComposable
internal fun toneColors(tone: Tone): ToneColors = LocalBrand.current.tone(tone)

/** WCAG 2.2 contrast ratio between two opaque colours. */
internal fun contrast(
    first: Color,
    second: Color,
): Float {
    val a = first.luminance()
    val b = second.luminance()
    return (maxOf(a, b) + LUMINANCE_OFFSET) / (minOf(a, b) + LUMINANCE_OFFSET)
}

private const val LUMINANCE_OFFSET = 0.05f

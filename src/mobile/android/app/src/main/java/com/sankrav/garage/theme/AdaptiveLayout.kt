package com.sankrav.garage.theme

import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width

/** A physical fold or hinge in window coordinates. A zero-width hinge is still a fold. */
internal data class Fold(
    val bounds: DpRect,
    val vertical: Boolean,
)

internal enum class PaneMode {
    /** One usable region, clear of any hinge. */
    Single,

    /** Book posture or a wide flat window: list or companion beside the detail. */
    TwoPane,

    /** Horizontal fold: media above the hinge, controls below. */
    Tabletop,
}

internal enum class NavigationKind {
    BottomBar,
    Rail,
}

/**
 * The resolved window arrangement (SPEC 2.2). Every screen reads its regions from here.
 *
 * [primary] is the single region, the detail pane or the tabletop controls region. [companion] is the list pane in
 * two-pane mode or the media region in tabletop mode. [navigation] bounds sit inside the window and never overlap
 * either pane.
 */
internal data class AdaptiveLayout(
    val mode: PaneMode,
    val navigationKind: NavigationKind,
    val navigation: DpRect,
    val primary: DpRect,
    val companion: DpRect? = null,
) {
    val list: DpRect? get() = companion.takeIf { mode == PaneMode.TwoPane }
    val detail: DpRect? get() = primary.takeIf { mode == PaneMode.TwoPane }
    val media: DpRect? get() = companion.takeIf { mode == PaneMode.Tabletop }
    val controls: DpRect? get() = primary.takeIf { mode == PaneMode.Tabletop }
}

/** The layout the shell resolved for the current window, or null outside the shell (previews, isolated tests). */
internal val LocalAdaptiveLayout = staticCompositionLocalOf<AdaptiveLayout?> { null }

/**
 * Resolves the window per SPEC 2.2. Physical folds are handled first; any fold, flat or accessibility fallback
 * that cannot hold two usable regions collapses to one region clear of the hinge.
 *
 * @param controlsFit false when a screen's own controls cannot fit the split regions.
 * @param navigation false for screens without app navigation (sign-in, setup); its bounds are then empty.
 */
internal fun resolveLayout(
    size: DpSize,
    fold: Fold?,
    fontScale: Float,
    controlsFit: Boolean = true,
    navigation: Boolean = true,
): AdaptiveLayout {
    val window = DpRect(Scale.none, Scale.none, size.width, size.height)
    val accessible = fontScale <= MAX_SPLIT_FONT_SCALE && controlsFit
    val chrome = if (navigation) Chrome(Scale.navRail, Scale.navBar) else Chrome(Scale.none, Scale.none)
    if (fold != null && crosses(window, fold)) {
        val (first, second) = regions(window, fold)
        val split = { region: DpRect -> if (fold.vertical) region.width else region.height }
        val usable =
            accessible && size.height >= Scale.heightMin && split(first) >= Scale.regionMin &&
                split(second) >= Scale.regionMin
        return when {
            !usable -> chrome.single(if (split(first) > split(second)) first else second)
            fold.vertical -> chrome.book(first, second)
            else -> chrome.tabletop(first, second)
        }
    }
    val wide = size.width >= Scale.expandedWidth
    return when {
        !accessible || !wide -> chrome.single(window)
        size.height < Scale.heightMin -> chrome.railOnly(window)
        else -> chrome.flat(window)
    }
}

private fun crosses(
    window: DpRect,
    fold: Fold,
): Boolean =
    if (fold.vertical) {
        fold.bounds.right > window.left && fold.bounds.left < window.right
    } else {
        fold.bounds.bottom > window.top && fold.bounds.top < window.bottom
    }

/** The two regions either side of the hinge, each kept [Scale.hingeClearance] away from it. */
private fun regions(
    window: DpRect,
    fold: Fold,
): Pair<DpRect, DpRect> {
    val gap = Scale.hingeClearance
    val bounds = fold.bounds
    return if (fold.vertical) {
        val start = (bounds.left - gap).coerceIn(window.left, window.right)
        val end = (bounds.right + gap).coerceIn(window.left, window.right)
        DpRect(window.left, window.top, start, window.bottom) to DpRect(end, window.top, window.right, window.bottom)
    } else {
        val top = (bounds.top - gap).coerceIn(window.top, window.bottom)
        val bottom = (bounds.bottom + gap).coerceIn(window.top, window.bottom)
        DpRect(window.left, window.top, window.right, top) to DpRect(window.left, bottom, window.right, window.bottom)
    }
}

/** Space reserved for navigation: rail width and bottom bar height, zero when the screen has none. */
private class Chrome(
    val rail: Dp,
    val bar: Dp,
) {
    fun single(region: DpRect): AdaptiveLayout {
        val (content, bar) = splitBottom(region)
        return AdaptiveLayout(PaneMode.Single, NavigationKind.BottomBar, bar, content)
    }

    /** Wide but short flat windows keep one pane and move navigation to the side to save height. */
    fun railOnly(window: DpRect): AdaptiveLayout {
        val (rail, content) = splitStart(window, rail)
        return AdaptiveLayout(PaneMode.Single, NavigationKind.Rail, rail, content)
    }

    fun book(
        first: DpRect,
        second: DpRect,
    ): AdaptiveLayout {
        if (first.width - rail >= Scale.regionMin) {
            val (rail, list) = splitStart(first, rail)
            return AdaptiveLayout(PaneMode.TwoPane, NavigationKind.Rail, rail, second, list)
        }
        val (detail, bar) = splitBottom(second)
        return AdaptiveLayout(PaneMode.TwoPane, NavigationKind.BottomBar, bar, detail, first)
    }

    fun tabletop(
        upper: DpRect,
        lower: DpRect,
    ): AdaptiveLayout {
        val (controls, bar) = splitBottom(lower)
        return AdaptiveLayout(PaneMode.Tabletop, NavigationKind.BottomBar, bar, controls, upper)
    }

    /** Rail first, then a 360 to 420 dp list, then at least 320 dp of detail; one pane when that cannot fit. */
    fun flat(window: DpRect): AdaptiveLayout {
        val (rail, rest) = splitStart(window, rail)
        val listWidth = minOf(Scale.listPaneMax, rest.width - Scale.detailPaneMin)
        if (listWidth < Scale.listPaneMin) return AdaptiveLayout(PaneMode.Single, NavigationKind.Rail, rail, rest)
        val (list, detail) = splitStart(rest, listWidth)
        return AdaptiveLayout(PaneMode.TwoPane, NavigationKind.Rail, rail, detail, list)
    }

    private fun splitBottom(region: DpRect): Pair<DpRect, DpRect> {
        val edge = (region.bottom - bar).coerceAtLeast(region.top)
        return DpRect(region.left, region.top, region.right, edge) to DpRect(region.left, edge, region.right, region.bottom)
    }
}

private fun splitStart(
    region: DpRect,
    width: Dp,
): Pair<DpRect, DpRect> {
    val edge = region.left + width
    return DpRect(region.left, region.top, edge, region.bottom) to DpRect(edge, region.top, region.right, region.bottom)
}

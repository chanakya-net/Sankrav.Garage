package com.sankrav.garage.core.ui

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import kotlin.math.roundToInt

/**
 * How far the keyboard, [imeBottom] pixels tall from the window's bottom edge, reaches into a region whose bottom edge
 * is at [regionBottom] in a window [windowHeight] pixels tall. Zero when the keyboard stays below the region.
 */
internal fun keyboardOverlap(
    imeBottom: Int,
    windowHeight: Int,
    regionBottom: Int,
): Int = (imeBottom - (windowHeight - regionBottom)).coerceAtLeast(0)

/**
 * A column that keeps its content above the keyboard by exactly the part of the keyboard that covers it. Unlike
 * imePadding it does not count the space below the column (a navigation bar, a hinge), and unlike resizing the window
 * it leaves the adaptive layout alone, so opening the keyboard never collapses a split.
 */
@Composable
internal fun KeyboardClearColumn(
    modifier: Modifier = Modifier,
    content: @Composable ColumnScope.() -> Unit,
) {
    val density = LocalDensity.current
    val ime = WindowInsets.ime.getBottom(density)
    val window = LocalWindowInfo.current.containerSize.height
    var bottom by remember { mutableIntStateOf(window) }
    val overlap = keyboardOverlap(ime, window, bottom)
    Column(
        modifier
            .onGloballyPositioned { bottom = it.boundsInWindow().bottom.roundToInt() }
            .padding(bottom = with(density) { overlap.toDp() }),
        content = content,
    )
}

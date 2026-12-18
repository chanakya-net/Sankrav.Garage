package com.sankrav.garage.features.intake

import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.BoxWithConstraintsScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.material3.adaptive.currentWindowAdaptiveInfoV2
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import com.sankrav.garage.theme.AdaptiveLayout
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.resolveLayout

/**
 * Resolves this route's own area with the shared SPEC 2.2 policy, wherever the shell places it: the hinge is mapped
 * into the area's coordinates, so book and tabletop postures split around it. Sheets opened inside get the same
 * regions in safe-drawing coordinates through [LocalAdaptiveLayout], keeping them clear of the hinge.
 *
 * @param posture a fold already in this area's coordinates, for previews and tests; the window's hinge otherwise.
 */
@Composable
internal fun IntakePanes(
    controlsFit: Boolean,
    modifier: Modifier = Modifier,
    posture: Fold? = null,
    content: @Composable BoxWithConstraintsScope.(AdaptiveLayout) -> Unit,
) {
    var origin by remember { mutableStateOf(Offset.Zero) }
    val density = LocalDensity.current
    val hinge =
        currentWindowAdaptiveInfoV2()
            .windowPosture.hingeList
            .firstOrNull { it.isSeparating || it.isOccluding || !it.isFlat }
    val insets = WindowInsets.safeDrawing.asPaddingValues()
    val safeLeft = insets.calculateLeftPadding(LocalLayoutDirection.current)
    val safeTop = insets.calculateTopPadding()
    BoxWithConstraints(modifier.fillMaxSize().onGloballyPositioned { origin = it.positionInWindow() }) {
        val (left, top) = with(density) { origin.x.toDp() to origin.y.toDp() }
        val fold =
            posture ?: hinge?.let {
                with(density) {
                    val bounds = it.bounds
                    Fold(
                        DpRect(bounds.left.toDp() - left, bounds.top.toDp() - top, bounds.right.toDp() - left, bounds.bottom.toDp() - top),
                        it.isVertical,
                    )
                }
            }
        val layout = resolveLayout(DpSize(maxWidth, maxHeight), fold, density.fontScale, controlsFit, navigation = false)
        CompositionLocalProvider(LocalAdaptiveLayout provides layout.shift(left - safeLeft, top - safeTop)) {
            content(layout)
        }
    }
}

private fun AdaptiveLayout.shift(
    dx: Dp,
    dy: Dp,
): AdaptiveLayout {
    fun DpRect.moved() = DpRect(left + dx, top + dy, right + dx, bottom + dy)
    return copy(navigation = navigation.moved(), primary = primary.moved(), companion = companion?.moved())
}

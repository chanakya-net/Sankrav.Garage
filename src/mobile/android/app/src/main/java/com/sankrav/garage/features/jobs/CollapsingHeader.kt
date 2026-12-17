package com.sankrav.garage.features.jobs

import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.rememberScrollableState
import androidx.compose.foundation.gestures.scrollable
import androidx.compose.foundation.layout.Box
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.constrainWidth
import kotlin.math.roundToInt

/** How far the header has scrolled away, in pixels from 0 (fully shown) to minus its height. */
internal class HeaderOffset {
    var height by mutableIntStateOf(0)
        private set
    var offset by mutableFloatStateOf(0f)

    /** Records the measured header. A shorter header pulls a stale offset back, so a drag never lands in a dead zone. */
    fun measured(height: Int) {
        this.height = height
        if (offset < -height) offset = -height.toFloat()
    }

    /** Moves the header by [delta] and returns how much of it was used. */
    fun consume(delta: Float): Float {
        val current = offset.coerceIn(-height.toFloat(), 0f)
        val next = (current + delta).coerceIn(-height.toFloat(), 0f)
        val used = next - current
        offset = next
        return used
    }
}

/**
 * The summary and actions scroll away before the [body] and return on a downward drag at its top.
 * The pinned identity sits outside this clipped scroll region. At large text sizes the
 * header itself can be dragged, so a header taller than the window never hides the tabs. [collapsed] scrolls the header
 * away, for example while the intake is edited in place.
 */
@Composable
internal fun CollapsingHeader(
    header: @Composable () -> Unit,
    body: @Composable () -> Unit,
    modifier: Modifier = Modifier,
    collapsed: Boolean = false,
    owner: Any? = null,
) {
    // A different [owner], such as another job in the same two-pane slot, starts with the header shown.
    val state = remember(owner) { HeaderOffset() }
    // An in-place editor gets the whole height, so the focused field and its save bar stay above the keyboard.
    LaunchedEffect(state, collapsed, state.height) { if (collapsed) state.offset = -state.height.toFloat() }
    val connection =
        remember(state) {
            object : NestedScrollConnection {
                override fun onPreScroll(
                    available: Offset,
                    source: NestedScrollSource,
                ): Offset = if (available.y < 0f) Offset(0f, state.consume(available.y)) else Offset.Zero

                override fun onPostScroll(
                    consumed: Offset,
                    available: Offset,
                    source: NestedScrollSource,
                ): Offset = if (available.y > 0f) Offset(0f, state.consume(available.y)) else Offset.Zero
            }
        }
    val drag = rememberScrollableState { delta -> state.consume(delta) }
    Layout(
        content = {
            Box(Modifier.scrollable(drag, Orientation.Vertical)) { header() }
            Box { body() }
        },
        modifier = modifier.nestedScroll(connection).clipToBounds(),
    ) { measurables, constraints ->
        val loose = constraints.copy(minHeight = 0)
        val top = measurables[0].measure(loose.copy(maxHeight = Constraints.Infinity))
        state.measured(top.height)
        val shown = (top.height + state.offset.roundToInt()).coerceIn(0, top.height)
        val rest = if (constraints.hasBoundedHeight) (constraints.maxHeight - shown).coerceAtLeast(0) else null
        val bottom = measurables[1].measure(if (rest != null) loose.copy(minHeight = rest, maxHeight = rest) else loose)
        val width = constraints.constrainWidth(maxOf(top.width, bottom.width))
        val height = if (constraints.hasBoundedHeight) constraints.maxHeight else shown + bottom.height
        layout(width, height) {
            top.place(0, shown - top.height)
            bottom.place(0, shown)
        }
    }
}

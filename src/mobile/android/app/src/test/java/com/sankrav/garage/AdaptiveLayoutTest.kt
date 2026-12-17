package com.sankrav.garage

import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width
import com.sankrav.garage.theme.AdaptiveLayout
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.NavigationKind
import com.sankrav.garage.theme.PaneMode
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.resolveLayout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal class AdaptiveLayoutTest {
    // Pixel 10 Pro Fold: inner 2076 x 2152 px and outer 1080 x 2364 px, reported in dp by the window manager.
    private val foldInner = DpSize(852.dp, 883.dp)
    private val foldOuter = DpSize(411.dp, 900.dp)
    private val bookHinge = Fold(DpRect(426.dp, 0.dp, 426.dp, 883.dp), vertical = true)
    private val tabletopHinge = Fold(DpRect(0.dp, 441.dp, 852.dp, 441.dp), vertical = false)

    private fun regions(layout: AdaptiveLayout) = listOfNotNull(layout.primary, layout.companion, layout.navigation)

    private fun assertClear(
        layout: AdaptiveLayout,
        fold: Fold,
    ) {
        val gap = Scale.hingeClearance
        for (region in regions(layout).filter { it.width > 0.dp && it.height > 0.dp }) {
            val clear =
                if (fold.vertical) {
                    region.right <= fold.bounds.left - gap || region.left >= fold.bounds.right + gap
                } else {
                    region.bottom <= fold.bounds.top - gap || region.top >= fold.bounds.bottom + gap
                }
            assertTrue("$region crosses the hinge", clear)
        }
    }

    private fun assertWidth(
        expected: Dp,
        rect: DpRect?,
    ) = assertEquals(expected, checkNotNull(rect).width)

    @Test
    fun compactPhoneUsesSinglePaneWithBottomBar() {
        val layout = resolveLayout(DpSize(360.dp, 800.dp), fold = null, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(NavigationKind.BottomBar, layout.navigationKind)
        assertEquals(DpRect(0.dp, 0.dp, 360.dp, 720.dp), layout.primary)
        assertEquals(DpRect(0.dp, 720.dp, 360.dp, 800.dp), layout.navigation)
        assertNull(layout.companion)
    }

    @Test
    fun widthBelowExpandedBoundaryStaysSingle() {
        val narrow = resolveLayout(DpSize(839.dp, 900.dp), fold = null, fontScale = 1f)
        assertEquals(PaneMode.Single, narrow.mode)
        assertEquals(NavigationKind.BottomBar, narrow.navigationKind)
        val wide = resolveLayout(DpSize(840.dp, 900.dp), fold = null, fontScale = 1f)
        assertEquals(PaneMode.TwoPane, wide.mode)
        assertEquals(NavigationKind.Rail, wide.navigationKind)
        assertWidth(Scale.navRail, wide.navigation)
        assertWidth(420.dp, wide.list)
        assertWidth(340.dp, wide.detail)
    }

    @Test
    fun wideFlatReservesRailThenListThenDetail() {
        val layout = resolveLayout(DpSize(1280.dp, 800.dp), fold = null, fontScale = 1f)
        assertEquals(DpRect(0.dp, 0.dp, 80.dp, 800.dp), layout.navigation)
        assertEquals(DpRect(80.dp, 0.dp, 500.dp, 800.dp), layout.list)
        assertEquals(DpRect(500.dp, 0.dp, 1280.dp, 800.dp), layout.detail)
    }

    @Test
    fun screensWithoutNavigationReserveNothing() {
        val layout = resolveLayout(DpSize(960.dp, 840.dp), fold = null, fontScale = 1f, navigation = false)
        assertEquals(PaneMode.TwoPane, layout.mode)
        assertWidth(0.dp, layout.navigation)
        assertEquals(DpRect(0.dp, 0.dp, 420.dp, 840.dp), layout.list)
        val phone = resolveLayout(DpSize(360.dp, 800.dp), fold = null, fontScale = 1f, navigation = false)
        assertEquals(DpRect(0.dp, 0.dp, 360.dp, 800.dp), phone.primary)
    }

    @Test
    fun fontScaleAboveLimitCollapsesFlatWindow() {
        val limit = resolveLayout(DpSize(960.dp, 840.dp), fold = null, fontScale = 1.65f)
        assertEquals(PaneMode.TwoPane, limit.mode)
        val doubled = resolveLayout(DpSize(960.dp, 840.dp), fold = null, fontScale = 2f)
        assertEquals(PaneMode.Single, doubled.mode)
        assertEquals(NavigationKind.BottomBar, doubled.navigationKind)
        assertEquals(DpRect(0.dp, 0.dp, 960.dp, 760.dp), doubled.primary)
    }

    @Test
    fun shortWideWindowKeepsOnePaneWithRail() {
        val layout = resolveLayout(DpSize(900.dp, 400.dp), fold = null, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(NavigationKind.Rail, layout.navigationKind)
        assertEquals(DpRect(80.dp, 0.dp, 900.dp, 400.dp), layout.primary)
    }

    @Test
    fun controlsThatDoNotFitCollapseToOnePane() {
        val flat = resolveLayout(DpSize(1280.dp, 800.dp), fold = null, fontScale = 1f, controlsFit = false)
        assertEquals(PaneMode.Single, flat.mode)
        val book = resolveLayout(foldInner, bookHinge, fontScale = 1f, controlsFit = false)
        assertEquals(PaneMode.Single, book.mode)
        assertClear(book, bookHinge)
    }

    @Test
    fun pixelFoldOuterDisplayIsSinglePane() {
        val layout = resolveLayout(foldOuter, fold = null, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(DpRect(0.dp, 0.dp, 411.dp, 820.dp), layout.primary)
    }

    @Test
    fun pixelFoldInnerFlatSplitsListAndDetail() {
        val layout = resolveLayout(foldInner, fold = null, fontScale = 1f)
        assertEquals(PaneMode.TwoPane, layout.mode)
        assertWidth(420.dp, layout.list)
        assertWidth(352.dp, layout.detail)
    }

    @Test
    fun bookPostureUsesEachSideAndKeepsHingeClear() {
        val layout = resolveLayout(foldInner, bookHinge, fontScale = 1f)
        assertEquals(PaneMode.TwoPane, layout.mode)
        assertEquals(NavigationKind.Rail, layout.navigationKind)
        assertEquals(DpRect(0.dp, 0.dp, 80.dp, 883.dp), layout.navigation)
        assertEquals(DpRect(80.dp, 0.dp, 418.dp, 883.dp), layout.list)
        assertEquals(DpRect(434.dp, 0.dp, 852.dp, 883.dp), layout.detail)
        assertClear(layout, bookHinge)
    }

    @Test
    fun bookWithNarrowStartPutsBottomBarUnderDetail() {
        val hinge = Fold(DpRect(340.dp, 0.dp, 340.dp, 840.dp), vertical = true)
        val layout = resolveLayout(DpSize(800.dp, 840.dp), hinge, fontScale = 1f)
        assertEquals(PaneMode.TwoPane, layout.mode)
        assertEquals(NavigationKind.BottomBar, layout.navigationKind)
        assertEquals(DpRect(0.dp, 0.dp, 332.dp, 840.dp), layout.list)
        assertEquals(DpRect(348.dp, 0.dp, 800.dp, 760.dp), layout.detail)
        assertEquals(DpRect(348.dp, 760.dp, 800.dp, 840.dp), layout.navigation)
        assertClear(layout, hinge)
    }

    @Test
    fun bookAtDoubleTextUsesOneRegionClearOfHinge() {
        val layout = resolveLayout(foldInner, bookHinge, fontScale = 2f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(NavigationKind.BottomBar, layout.navigationKind)
        assertEquals(DpRect(434.dp, 0.dp, 852.dp, 803.dp), layout.primary)
        assertClear(layout, bookHinge)
    }

    @Test
    fun foldOnShortWindowUsesOneRegion() {
        val hinge = Fold(DpRect(450.dp, 0.dp, 470.dp, 400.dp), vertical = true)
        val layout = resolveLayout(DpSize(920.dp, 400.dp), hinge, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertClear(layout, hinge)
    }

    @Test
    fun narrowHalfFoldKeepsLargerRegion() {
        val hinge = Fold(DpRect(200.dp, 0.dp, 224.dp, 840.dp), vertical = true)
        val layout = resolveLayout(DpSize(900.dp, 840.dp), hinge, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(232.dp, layout.primary.left)
        assertClear(layout, hinge)
    }

    @Test
    fun tabletopPutsMediaAboveAndControlsBelow() {
        val size = DpSize(883.dp, 852.dp)
        val hinge = Fold(DpRect(0.dp, 426.dp, 883.dp, 426.dp), vertical = false)
        val layout = resolveLayout(size, hinge, fontScale = 1f)
        assertEquals(PaneMode.Tabletop, layout.mode)
        assertEquals(DpRect(0.dp, 0.dp, 883.dp, 418.dp), layout.media)
        assertEquals(DpRect(0.dp, 434.dp, 883.dp, 772.dp), layout.controls)
        assertEquals(DpRect(0.dp, 772.dp, 883.dp, 852.dp), layout.navigation)
        assertNull(layout.list)
        assertClear(layout, hinge)
    }

    @Test
    fun tabletopAtDoubleTextKeepsControlsRegion() {
        val layout = resolveLayout(foldInner, tabletopHinge, fontScale = 2f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(449.dp, layout.primary.top)
        assertNull(layout.media)
        assertClear(layout, tabletopHinge)
    }

    @Test
    fun tabletopWithShortUpperHalfUsesLowerRegion() {
        val hinge = Fold(DpRect(0.dp, 300.dp, 852.dp, 300.dp), vertical = false)
        val layout = resolveLayout(foldInner, hinge, fontScale = 1f)
        assertEquals(PaneMode.Single, layout.mode)
        assertEquals(308.dp, layout.primary.top)
        assertClear(layout, hinge)
    }

    @Test
    fun hingeOutsideWindowIsIgnored() {
        val hinge = Fold(DpRect(1200.dp, 0.dp, 1220.dp, 840.dp), vertical = true)
        val layout = resolveLayout(DpSize(960.dp, 840.dp), hinge, fontScale = 1f)
        assertEquals(PaneMode.TwoPane, layout.mode)
        assertEquals(NavigationKind.Rail, layout.navigationKind)
    }
}

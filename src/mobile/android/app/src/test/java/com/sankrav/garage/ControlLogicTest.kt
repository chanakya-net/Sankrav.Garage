package com.sankrav.garage

import com.sankrav.garage.core.ui.fuelLevelAt
import com.sankrav.garage.core.ui.keyboardOverlap
import com.sankrav.garage.core.ui.showsCounter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

internal class ControlLogicTest {
    @Test
    fun keyboardClearsOnlyThePartOfARegionItCovers() {
        // A 2400 px window: a page ending 200 px above the bottom (navigation bar) under a 900 px keyboard.
        assertEquals(700, keyboardOverlap(imeBottom = 900, windowHeight = 2400, regionBottom = 2200))
        assertEquals(0, keyboardOverlap(imeBottom = 0, windowHeight = 2400, regionBottom = 2200))
        // The upper tabletop region ends far above the keyboard.
        assertEquals(0, keyboardOverlap(imeBottom = 900, windowHeight = 2400, regionBottom = 1100))
        assertEquals(900, keyboardOverlap(imeBottom = 900, windowHeight = 2400, regionBottom = 2400))
    }

    @Test
    fun counterAppearsOnlyNearTheLimit() {
        assertFalse(showsCounter(5, 32))
        assertFalse(showsCounter(128, 160))
        assertTrue(showsCounter(129, 160))
        assertFalse(showsCounter(1_600, 2_000))
        assertTrue(showsCounter(1_601, 2_000))
        assertTrue(showsCounter(2_400, 2_000))
    }

    @Test
    fun fuelLevelFollowsTouchPosition() {
        val width = 800f
        val cases = mapOf(0f to 0, 40f to 0, 50f to 1, 400f to 4, 750f to 8, 800f to 8, -20f to 0, 900f to 8)
        for ((x, expected) in cases) assertEquals("x=$x", expected, fuelLevelAt(x, width))
    }

    @Test
    fun fuelLevelMirrorsInRightToLeft() {
        assertEquals(8, fuelLevelAt(0f, 800f, rtl = true))
        assertEquals(1, fuelLevelAt(750f, 800f, rtl = true))
        assertEquals(0, fuelLevelAt(10f, 0f))
    }
}

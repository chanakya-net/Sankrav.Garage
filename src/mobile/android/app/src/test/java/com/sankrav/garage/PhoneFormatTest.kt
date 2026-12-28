package com.sankrav.garage

import com.sankrav.garage.core.text.PhoneFormat
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal class PhoneFormatTest {
    @Test
    fun indiaHintIsOnlyShownForLocalMobileInput() {
        assertTrue(PhoneFormat.showIndiaPrefix(""))
        assertTrue(PhoneFormat.showIndiaPrefix("98765"))
        assertTrue(PhoneFormat.showIndiaPrefix("98765 43210"))
        assertFalse(PhoneFormat.showIndiaPrefix("+91 98765 43210"))
        assertFalse(PhoneFormat.showIndiaPrefix("919876543210"))
        assertFalse(PhoneFormat.showIndiaPrefix("+65 8123 4567"))
        assertFalse(PhoneFormat.showIndiaPrefix("044 2345 6789"))
    }

    @Test
    fun groupsIndianMobileNumbers() {
        assertEquals("98765 43210", PhoneFormat.group("9876543210"))
        assertEquals("98765 43210", PhoneFormat.group(" 98765-43210 ".replace("-", "")))
        assertEquals("+91 98765 43210", PhoneFormat.group("+919876543210"))
        assertEquals("+91 98765 43210", PhoneFormat.group("919876543210"))
        assertEquals("044 2345 6789", PhoneFormat.group("044 2345 6789"))
        assertEquals("", PhoneFormat.group(null))
    }

    @Test
    fun tenDigitsAreSavedWithTheCountryCodeAsTheServerDoes() {
        assertEquals("+91 98765 43210", PhoneFormat.saved("9876543210"))
        assertEquals("+91 98765 43210", PhoneFormat.saved(" (98765) 43-210 "))
        assertEquals("+91 9876543210", PhoneFormat.saved("+91 9876543210"))
        assertEquals("+65 8123 4567", PhoneFormat.saved("+65 8123 4567"))
        assertEquals("+9876543210", PhoneFormat.saved("+9876543210"))
        assertEquals("020 2712 3456", PhoneFormat.saved("020 2712 3456"))
        assertEquals("98765 43210 home", PhoneFormat.saved("98765 43210 home"))
    }

    @Test
    fun sharedPhonesCompareOnTheLastTenDigits() {
        assertEquals("9876543210", PhoneFormat.lastTenDigits("+91 98765-43210"))
        assertTrue(PhoneFormat.isSameNumber("+91 98765 43210", "09876543210"))
        assertFalse(PhoneFormat.isSameNumber("98765 43210", "98765 43211"))
        assertFalse(PhoneFormat.isSameNumber("", ""))
    }

    @Test
    fun dialNumberKeepsOnlyDigitsAndALeadingPlus() {
        assertEquals("+919876543210", PhoneFormat.dialNumber("+91 98765 43210"))
        assertEquals("9876543210", PhoneFormat.dialNumber("(98765) 43210"))
        assertNull(PhoneFormat.dialNumber("n/a"))
        assertNull(PhoneFormat.dialNumber(null))
    }
}

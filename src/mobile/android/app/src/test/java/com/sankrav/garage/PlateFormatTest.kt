package com.sankrav.garage

import com.sankrav.garage.core.text.PlateFormat
import org.junit.Assert.assertEquals
import org.junit.Test

internal class PlateFormatTest {
    @Test
    fun displayFormMatchesTheServer() {
        assertEquals("KL 07 AB 1234", PlateFormat.format("kl 07  ab 1234"))
        assertEquals("", PlateFormat.format(null))
        assertEquals("", PlateFormat.format("   "))
    }

    @Test
    fun searchFormKeepsLettersAndDigitsOnly() {
        assertEquals("MH12AB1234", PlateFormat.searchForm("mh 12-ab 1234"))
        assertEquals("MH12AB1234", PlateFormat.searchForm("MH12AB1234"))
    }

    @Test
    fun commonIndianPlatesAreGroupedForReading() {
        val cases =
            mapOf(
                "KA01AB1234" to "KA 01 AB 1234",
                "ka-01-ab-1234" to "KA 01 AB 1234",
                "DL3CAB1234" to "DL 3 CAB 1234",
                "MH12 1234" to "MH 12 1234",
                "22BH1234AA" to "22 BH 1234 AA",
            )
        for ((typed, grouped) in cases) assertEquals(typed, grouped, PlateFormat.group(typed))
    }

    @Test
    fun badgeAndSearchShareOneGrouping() {
        val cases =
            mapOf(
                "mh12ab1234" to "MH 12 AB 1234",
                "KA011234" to "KA 01 1234",
                " kl 07  ab 1234 " to "KL 07 AB 1234",
                "TEMP-123" to "TEMP-123",
                "" to "",
            )
        for ((typed, grouped) in cases) assertEquals(typed, grouped, PlateFormat.group(typed))
    }

    @Test
    fun unrecognisedPlatesKeepTheirTypedShape() {
        assertEquals("TEMP REG 9", PlateFormat.group("temp reg 9"))
        assertEquals("", PlateFormat.group(null))
    }
}

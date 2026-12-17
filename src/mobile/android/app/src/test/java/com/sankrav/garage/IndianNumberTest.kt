package com.sankrav.garage

import com.sankrav.garage.core.text.IndianNumber
import org.junit.Assert.assertEquals
import org.junit.Test

internal class IndianNumberTest {
    @Test
    fun groupsDigitsTheIndianWay() {
        val cases =
            mapOf(
                "0" to "0",
                "999" to "999",
                "1000" to "1,000",
                "74444" to "74,444",
                "100000" to "1,00,000",
                "9999999" to "99,99,999",
                "-1234567" to "-12,34,567",
                "007" to "7",
            )
        for ((raw, grouped) in cases) assertEquals(raw, grouped, IndianNumber.group(raw))
        assertEquals("1,25,000", IndianNumber.group(125000L))
    }

    @Test
    fun nonIntegersAreReturnedUnchanged() {
        assertEquals("12.5", IndianNumber.group("12.5"))
        assertEquals("abc", IndianNumber.group("abc"))
        assertEquals("", IndianNumber.group(""))
    }
}

package com.sankrav.garage

import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.money.MoneyMath
import kotlinx.serialization.Serializable
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

@Serializable
private data class MoneyContract(
    val version: Int,
    val parseQuantity: List<QuantityCase>,
    val lineTotals: List<LineTotalCase>,
    val workedExample: WorkedExample,
    val formatRupees: List<FormatCase>,
)

@Serializable
private data class QuantityCase(
    val text: String,
    val valid: Boolean,
    val normalized: String? = null,
)

@Serializable
private data class LineTotalCase(
    val quantity: String,
    val unitPricePaise: Long,
    val totalPaise: Long,
)

@Serializable
private data class WorkedLine(
    val quantity: String,
    val unitPricePaise: Long,
)

@Serializable
private data class WorkedExample(
    val estimateV1: List<WorkedLine>,
    val estimateV1TotalPaise: Long,
    val estimateV2: List<WorkedLine>,
    val estimateV2TotalPaise: Long,
    val completion: List<WorkedLine>,
    val completionTotalPaise: Long,
)

@Serializable
private data class FormatCase(
    val paise: Long,
    val text: String,
)

internal class MoneyMathContractTest {
    private val contract: MoneyContract by lazy {
        val stream = checkNotNull(javaClass.classLoader?.getResourceAsStream("money-v1.json"))
        garageJson.decodeFromString<MoneyContract>(stream.bufferedReader().use { it.readText() })
    }

    @Test
    fun parseQuantityMatchesSharedContract() {
        assertEquals(1, contract.version)
        for (case in contract.parseQuantity) {
            val actual = MoneyMath.normalizeQuantity(case.text)
            if (case.valid) {
                assertEquals("Quantity '${case.text}'", case.normalized, actual)
            } else {
                assertNull("Expected invalid quantity '${case.text}'", actual)
            }
        }
    }

    @Test
    fun lineTotalsAndWorkedExamplesMatchSharedContract() {
        for (case in contract.lineTotals) {
            val quantity = checkNotNull(MoneyMath.parseQuantity(case.quantity))
            val total = MoneyMath.lineTotalPaise(quantity, case.unitPricePaise)
            assertEquals("Line ${case.quantity} * ${case.unitPricePaise}", case.totalPaise, total)
        }
        assertEquals(contract.workedExample.estimateV1TotalPaise, sumLines(contract.workedExample.estimateV1))
        assertEquals(contract.workedExample.estimateV2TotalPaise, sumLines(contract.workedExample.estimateV2))
        assertEquals(contract.workedExample.completionTotalPaise, sumLines(contract.workedExample.completion))
    }

    @Test
    fun formatRupeesMatchesSharedContract() {
        for (case in contract.formatRupees) {
            assertEquals("Paise ${case.paise}", case.text, MoneyMath.formatRupees(case.paise))
        }
    }

    @Test
    fun rupeesInputPreservesPaiseIncludingBackendCeiling() {
        assertEquals("", MoneyMath.rupeesInput(null))
        assertEquals("350.50", MoneyMath.rupeesInput(35050))
        assertEquals("600", MoneyMath.rupeesInput(60000))
        assertEquals(12345678L, MoneyMath.parseRupees(" 1,23,456.78 "))
        assertEquals(9999999999L, MoneyMath.parseRupees("99,999,999.99"))
        assertEquals(10000000000L, MoneyMath.parseRupees("10,00,00,000.0"))
        for (paise in listOf(0L, 1L, 9L, 10L, 99L, 100L, 101L, 9999999999L, 10000000000L)) {
            assertEquals(paise, MoneyMath.parseRupees(MoneyMath.rupeesInput(paise)))
        }
    }

    @Test
    fun rejectsBadRupeeInput() {
        val invalid = listOf("", "   ", "+1", "-0", ".50", "1.", "1.234", "2e3", "1,2", "1,,000", "100000000.01", "000000001", "100000001")
        invalid.forEach { assertNull(it, MoneyMath.parseRupees(it)) }
    }

    @Test
    fun rejectsQuantityWithMoreThanFiveWholeDigitsLikeApiAndWeb() {
        // The API and PWA both use ^-?\d{1,5}(\.\d{1,3})?$, so leading zeros never widen the whole part.
        assertEquals("1", MoneyMath.normalizeQuantity("00001"))
        assertEquals("99999.999", MoneyMath.normalizeQuantity("99999.999"))
        for (text in listOf("000001", "-000001", "000001.5", "0000000000.25", "100000")) {
            assertNull(text, MoneyMath.parseQuantity(text))
        }
    }

    private fun sumLines(lines: List<WorkedLine>): Long =
        lines.sumOf { line ->
            MoneyMath.lineTotalPaise(checkNotNull(MoneyMath.parseQuantity(line.quantity)), line.unitPricePaise)
        }
}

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

    private fun sumLines(lines: List<WorkedLine>): Long =
        lines.sumOf { line ->
            MoneyMath.lineTotalPaise(checkNotNull(MoneyMath.parseQuantity(line.quantity)), line.unitPricePaise)
        }
}

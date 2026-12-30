package com.sankrav.garage

import com.sankrav.garage.core.damage.DamageGeometry
import com.sankrav.garage.core.damage.DamageOutput
import com.sankrav.garage.core.damage.DamagePart
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.sin

class DamageGeometryTest {
    private val size = DamageOutput.MASK

    private fun output(vararg areas: Pair<Float, (Int, Int) -> Boolean>): DamageOutput {
        val scores = FloatArray(areas.size * DamageOutput.CLASSES) { -9f }
        val masks = FloatArray(areas.size * size * size)
        areas.forEachIndexed { index, (score, inside) ->
            scores[index * DamageOutput.CLASSES] = score
            for (y in 0 until size) for (x in 0 until size) masks[(index * size + y) * size + x] = if (inside(x, y)) 5f else -5f
        }
        return DamageOutput(scores, masks)
    }

    private fun ovals(
        output: DamageOutput,
        width: Int = 2000,
        height: Int = 1000,
    ) = DamageGeometry.ovals(output, width, height, .3f)

    @Test
    fun unsureAreasLeaveNoMark() {
        assertTrue(ovals(output(-2f to { x, y -> x in 29..43 && y in 29..43 })).isEmpty())
    }

    @Test
    fun aScoreAtTheLimitCounts() {
        val even = output(0f to { x, y -> x in 29..43 && y in 29..43 })
        assertEquals(1, DamageGeometry.ovals(even, 1000, 1000, .5f).size)
        assertEquals(1, DamageGeometry.possible(listOf(DamagePart(even, .5f)), emptyList(), 1000, 1000, 3).size)
    }

    @Test
    fun ovalSurroundsTheWholeArea() {
        val oval = ovals(output(2f to { x, y -> x in 29..42 && y in 29..42 })).single()
        assertEquals(.462f, oval.x, .01f)
        assertEquals(.462f, oval.y, .01f)
        val angle = Math.toRadians(-oval.degrees.toDouble())
        for ((x, y) in listOf(.372 to .372, .551 to .372, .372 to .551, .551 to .551)) {
            val dx = x - oval.x
            val dy = (y - oval.y) / 2
            val across = (dx * cos(angle) - dy * sin(angle)) / oval.radiusX
            val down = (dx * sin(angle) + dy * cos(angle)) / oval.radiusY
            assertTrue(hypot(across, down) < 1)
        }
    }

    @Test
    fun nearbyMarksShareOneOvalAndDistantMarksDoNot() {
        val near = output(2f to { x, _ -> x in 29..35 }, 2f to { x, _ -> x in 37..43 })
        val far = output(2f to { x, y -> x in 4..11 && y in 29..43 }, 2f to { x, y -> x in 61..68 && y in 29..43 })
        assertEquals(1, ovals(near).size)
        assertEquals(2, ovals(far).size)
    }

    @Test
    fun aMarkInAnEnlargedPartLandsInItsPlaceInThePhoto() {
        val part = DamagePart(output(2f to { x, y -> x in 35..42 && y in 35..42 }), .5f, left = .5f, top = .5f, share = .5f)
        val oval = DamageGeometry.possible(listOf(part), emptyList(), 2000, 1000, 3).single()
        assertEquals(.75f, oval.x, .01f)
        assertEquals(.75f, oval.y, .01f)
    }

    @Test
    fun onlyTheLikeliestNewMarksAreAsked() {
        val sure = output(2f to { x, y -> x in 4..14 && y in 4..14 })
        val weak =
            output(
                2f to { x, y -> x in 5..13 && y in 5..13 },
                -1.2f to { x, y -> x in 60..66 && y in 4..14 },
                -.9f to { x, y -> x in 4..10 && y in 60..70 },
                -3f to { x, y -> x in 60..66 && y in 60..70 },
            )
        val asked = DamageGeometry.possible(listOf(DamagePart(weak, .2f)), ovals(sure), 1000, 1000, 3)
        assertEquals(2, asked.size)
        assertTrue(asked[0].y > .7f && asked[1].x > .7f)
        assertEquals(listOf(asked[0]), DamageGeometry.possible(listOf(DamagePart(weak, .2f)), ovals(sure), 1000, 1000, 1))
    }

    @Test
    fun ovalNeverLeavesThePhoto() {
        for ((width, height) in listOf(2000 to 1000, 1000 to 2000, 300 to 300)) {
            val oval = ovals(output(2f to { _, _ -> true }), width, height).single()
            val high = oval.radiusY * width / height
            assertTrue(abs(oval.degrees) < .01f)
            assertTrue(oval.x - oval.radiusX >= 0 && oval.x + oval.radiusX <= 1)
            assertTrue(oval.y - high >= 0 && oval.y + high <= 1)
        }
    }
}

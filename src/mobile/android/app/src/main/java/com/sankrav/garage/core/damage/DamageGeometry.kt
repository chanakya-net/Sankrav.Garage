package com.sankrav.garage.core.damage

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.sqrt

/** One line around damage. The centre is a fraction of the width and height, both radii are fractions of the width. */
internal data class DamageOval(
    val x: Float,
    val y: Float,
    val radiusX: Float,
    val radiusY: Float,
    val degrees: Float,
)

/** Raw model output for one photo. Scores hold [CLASSES] values per area, masks hold [MASK] x [MASK] values per area. */
internal class DamageOutput(
    val scores: FloatArray,
    val masks: FloatArray,
) {
    companion object {
        const val CLASSES = 2
        const val MASK = 78
    }
}

/**
 * Model output for a square share of the photo. The place is a fraction of the width and height, and only areas with a
 * score of at least [threshold] count, as in the accuracy tests.
 */
internal class DamagePart(
    val output: DamageOutput,
    val threshold: Float,
    val left: Float = 0f,
    val top: Float = 0f,
    val share: Float = 1f,
)

/** Where one area lies in the photo, and how sure the model is of it. */
private class Found(
    val x: Float,
    val y: Float,
    val score: Float,
)

private class Point(
    val x: Double,
    val y: Double,
)

private class Grid(
    val width: Int,
    val height: Int,
) {
    val on = BooleanArray(width * height)
}

/**
 * Turns the model's areas into ovals. Follows ovals() and groups() of web_check.py in the training project, so a photo
 * gets the same marks as in the accuracy tests: nearby areas share one oval, and no oval leaves the photo.
 */
internal object DamageGeometry {
    private const val WORK = 512
    private const val JOIN = .018
    private const val SLIMMEST = .3

    /** A mark with this share inside a sure oval is the same damage. */
    private const val KNOWN = .3f
    private const val STEPS = 7

    fun ovals(
        output: DamageOutput,
        width: Int,
        height: Int,
        threshold: Float,
    ): List<DamageOval> {
        val area = workspace(width, height)
        paint(DamagePart(output, threshold), area)
        return outline(area)
    }

    /**
     * Marks that a person should confirm: joined over all [parts], without those already inside a [sure] oval. Only
     * the [most] likely ones are kept, so that nobody has to answer a long list.
     */
    fun possible(
        parts: List<DamagePart>,
        sure: List<DamageOval>,
        width: Int,
        height: Int,
        most: Int,
    ): List<DamageOval> {
        val area = workspace(width, height)
        val found = parts.flatMap { paint(it, area) }
        val ratio = height.toFloat() / width
        return outline(area)
            .filter { covered(it, sure, ratio) < KNOWN }
            .sortedByDescending { oval -> found.filter { holds(oval, it.x, it.y, ratio) }.maxOfOrNull { it.score } ?: 0f }
            .take(most)
    }

    private fun holds(
        oval: DamageOval,
        x: Float,
        y: Float,
        ratio: Float,
    ): Boolean {
        val angle = oval.degrees * PI.toFloat() / 180
        val dx = x - oval.x
        val dy = (y - oval.y) * ratio
        val across = (dx * cos(angle) + dy * sin(angle)) / oval.radiusX
        val down = (dy * cos(angle) - dx * sin(angle)) / oval.radiusY
        return across * across + down * down <= 1f
    }

    /** The share of [oval] that lies inside the [others], from evenly spread points. */
    private fun covered(
        oval: DamageOval,
        others: List<DamageOval>,
        ratio: Float,
    ): Float {
        val angle = oval.degrees * PI.toFloat() / 180
        var all = 0
        var inside = 0
        for (row in -STEPS..STEPS) {
            for (column in -STEPS..STEPS) {
                if (row * row + column * column > STEPS * STEPS) continue
                val across = oval.radiusX * column / STEPS
                val down = oval.radiusY * row / STEPS
                val x = oval.x + across * cos(angle) - down * sin(angle)
                val y = oval.y + (across * sin(angle) + down * cos(angle)) / ratio
                all++
                if (others.any { holds(it, x, y, ratio) }) inside++
            }
        }
        return inside.toFloat() / all
    }

    private fun workspace(
        width: Int,
        height: Int,
    ): Grid {
        val scale = min(1.0, WORK.toDouble() / max(width, height))
        return Grid(max(1, (width * scale).roundToInt()), max(1, (height * scale).roundToInt()))
    }

    private fun outline(area: Grid): List<DamageOval> {
        val radius = max(3, (JOIN * max(area.width, area.height)).toInt())
        val pad = 2 * radius
        return components(widen(area, radius, pad)).map { oval(hull(it), pad, area) }
    }

    private fun paint(
        part: DamagePart,
        area: Grid,
    ): List<Found> =
        (0 until part.output.scores.size / DamageOutput.CLASSES).mapNotNull { index ->
            val score = 1f / (1f + exp(-part.output.scores[index * DamageOutput.CLASSES]))
            if (score >= part.threshold) paint(part, index, area, score) else null
        }

    /** Bilinear with half-pixel centres, as the model's own mask step does. */
    private fun paint(
        part: DamagePart,
        index: Int,
        area: Grid,
        score: Float,
    ): Found? {
        val masks = part.output.masks
        val left0 = (part.left * area.width).roundToInt()
        val top0 = (part.top * area.height).roundToInt()
        val width = min(area.width - left0, (part.share * area.width).roundToInt())
        val height = min(area.height - top0, (part.share * area.height).roundToInt())
        var count = 0
        var sumX = 0L
        var sumY = 0L
        val size = DamageOutput.MASK
        val start = index * size * size
        for (y in 0 until height) {
            val sy = ((y + .5f) * size / height - .5f).coerceIn(0f, size - 1f)
            val top = sy.toInt()
            val bottom = min(top + 1, size - 1)
            val fy = sy - top
            for (x in 0 until width) {
                val sx = ((x + .5f) * size / width - .5f).coerceIn(0f, size - 1f)
                val left = sx.toInt()
                val right = min(left + 1, size - 1)
                val fx = sx - left
                val upper = masks[start + top * size + left] * (1 - fx) + masks[start + top * size + right] * fx
                val lower = masks[start + bottom * size + left] * (1 - fx) + masks[start + bottom * size + right] * fx
                if (upper * (1 - fy) + lower * fy <= 0f) continue
                area.on[(y + top0) * area.width + x + left0] = true
                count++
                sumX += x
                sumY += y
            }
        }
        if (count == 0) return null
        val middleX = left0 + sumX.toFloat() / count + .5f
        val middleY = top0 + sumY.toFloat() / count + .5f
        return Found(middleX / area.width, middleY / area.height, score)
    }

    /** Grows every area by a disc, so marks that almost touch become one. */
    private fun widen(
        area: Grid,
        radius: Int,
        pad: Int,
    ): Grid {
        val grown = Grid(area.width + 2 * pad, area.height + 2 * pad)
        val reach = IntArray(2 * radius + 1) { sqrt((radius * radius - (it - radius) * (it - radius)).toDouble()).roundToInt() }
        for (at in area.on.indices) {
            if (!area.on[at]) continue
            val x = at % area.width + pad
            val y = at / area.width + pad
            for (dy in -radius..radius) {
                val centre = (y + dy) * grown.width + x
                val side = reach[dy + radius]
                grown.on.fill(true, centre - side, centre + side + 1)
            }
        }
        return grown
    }

    /** The leftmost and rightmost pixel of every row are enough to build a convex outline. */
    private fun components(grid: Grid): List<List<Point>> {
        val left = grid.on.copyOf()
        val found = mutableListOf<List<Point>>()
        val queue = IntArray(left.size)
        for (seed in left.indices) {
            if (!left[seed]) continue
            val rows = sortedMapOf<Int, IntArray>()
            var tail = 0
            queue[tail++] = seed
            left[seed] = false
            var head = 0
            while (head < tail) {
                val at = queue[head++]
                val x = at % grid.width
                val y = at / grid.width
                val span = rows.getOrPut(y) { intArrayOf(x, x) }
                span[0] = min(span[0], x)
                span[1] = max(span[1], x)
                for (next in neighbours(x, y, grid).filter { left[it] }) {
                    left[next] = false
                    queue[tail++] = next
                }
            }
            found += rows.flatMap { (y, span) -> span.map { Point(it.toDouble(), y.toDouble()) } }
        }
        return found
    }

    private fun neighbours(
        x: Int,
        y: Int,
        grid: Grid,
    ) = sequence {
        for (ny in max(0, y - 1)..min(grid.height - 1, y + 1)) {
            for (nx in max(0, x - 1)..min(grid.width - 1, x + 1)) yield(ny * grid.width + nx)
        }
    }

    private fun hull(points: List<Point>): List<Point> {
        val sorted = points.sortedWith(compareBy({ it.x }, { it.y }))

        fun half(source: List<Point>): List<Point> {
            val line = mutableListOf<Point>()
            for (point in source) {
                while (line.size > 1 && turn(line[line.size - 2], line.last(), point) <= 0) line.removeAt(line.lastIndex)
                line += point
            }
            return line.dropLast(1)
        }
        return half(sorted) + half(sorted.reversed())
    }

    private fun turn(
        a: Point,
        b: Point,
        c: Point,
    ) = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)

    private class Box(
        val centre: Point,
        val halfWidth: Double,
        val halfHeight: Double,
        val angle: Double,
    ) {
        val size = halfWidth * halfHeight
    }

    private fun boxAt(
        hull: List<Point>,
        angle: Double,
    ): Box {
        val c = cos(angle)
        val s = sin(angle)
        val along = hull.map { it.x * c + it.y * s }
        val across = hull.map { it.y * c - it.x * s }
        val u = (along.min() + along.max()) / 2
        val v = (across.min() + across.max()) / 2
        return Box(Point(u * c - v * s, u * s + v * c), (along.max() - along.min()) / 2, (across.max() - across.min()) / 2, angle)
    }

    /** The tightest rotated box gives the direction, then the oval grows until it holds the whole outline. */
    private fun oval(
        hull: List<Point>,
        pad: Int,
        area: Grid,
    ): DamageOval {
        val box =
            hull.indices
                .map { index ->
                    val next = hull[(index + 1) % hull.size]
                    boxAt(hull, atan2(next.y - hull[index].y, next.x - hull[index].x))
                }.minBy { it.size }
        val wide = max(box.halfWidth, 1.0)
        val high = max(max(box.halfHeight, 1.0), SLIMMEST * wide)
        val long = max(wide, SLIMMEST * high)
        val c = cos(box.angle)
        val s = sin(box.angle)
        val grow =
            hull.maxOf {
                val dx = it.x - box.centre.x
                val dy = it.y - box.centre.y
                hypot((dx * c + dy * s) / long, (dy * c - dx * s) / high)
            }
        return inside(Box(Point(box.centre.x - pad, box.centre.y - pad), long * grow, high * grow, box.angle), area)
    }

    /** An oval that would cross the edge is redrawn upright within the photo. */
    private fun inside(
        oval: Box,
        area: Grid,
    ): DamageOval {
        val c = abs(cos(oval.angle))
        val s = abs(sin(oval.angle))
        val reachX = hypot(oval.halfWidth * c, oval.halfHeight * s)
        val reachY = hypot(oval.halfWidth * s, oval.halfHeight * c)
        val edge = max(area.width, area.height) / 100.0
        val left = max(oval.centre.x - reachX, edge)
        val right = min(oval.centre.x + reachX, area.width - 1 - edge)
        val top = max(oval.centre.y - reachY, edge)
        val bottom = min(oval.centre.y + reachY, area.height - 1 - edge)
        val fits =
            left == oval.centre.x - reachX && right == oval.centre.x + reachX &&
                top == oval.centre.y - reachY && bottom == oval.centre.y + reachY
        val result =
            if (fits) {
                oval
            } else {
                Box(Point((left + right) / 2, (top + bottom) / 2), max((right - left) / 2, 2.0), max((bottom - top) / 2, 2.0), 0.0)
            }
        return DamageOval(
            x = ((result.centre.x + .5) / area.width).toFloat(),
            y = ((result.centre.y + .5) / area.height).toFloat(),
            radiusX = (result.halfWidth / area.width).toFloat(),
            radiusY = (result.halfHeight / area.width).toFloat(),
            degrees = (result.angle * 180 / PI).toFloat(),
        )
    }
}

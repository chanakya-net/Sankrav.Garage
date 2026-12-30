package com.sankrav.garage.core.damage

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import androidx.compose.ui.graphics.toArgb
import androidx.core.graphics.withRotation
import com.sankrav.garage.theme.MarkColors
import kotlin.math.max

/** Draws the ovals into the photo itself, so every place that shows the uploaded picture shows them too. */
internal object DamageDrawing {
    fun draw(
        photo: Bitmap,
        ovals: List<DamageOval>,
    ) {
        val canvas = Canvas(photo)
        val line = max(2f, max(photo.width, photo.height) / 250f)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
        for (oval in ovals) {
            val x = oval.x * photo.width
            val y = oval.y * photo.height
            val across = oval.radiusX * photo.width
            val down = oval.radiusY * photo.width
            canvas.withRotation(oval.degrees, x, y) {
                for ((colour, width) in listOf(MarkColors.edge.toArgb() to line * 2, MarkColors.line.toArgb() to line)) {
                    paint.color = colour
                    paint.strokeWidth = width
                    drawOval(x - across, y - down, x + across, y + down, paint)
                }
            }
        }
    }
}

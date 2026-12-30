package com.sankrav.garage.features.photos

import android.graphics.Bitmap
import android.graphics.BitmapRegionDecoder
import android.graphics.Rect
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.damage.DamageOval
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.awaitsAnswer
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.theme.MarkColors
import com.sankrav.garage.theme.Scale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import kotlin.math.PI
import kotlin.math.ceil
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

/**
 * Asks about possible damage, one photo at a time, once the camera is closed. Closing the sheet counts as No for what
 * is left. The sheet goes away by itself when the photo stops waiting, even if nothing in the queue changes.
 */
@Composable
internal fun DamageQuestions(
    task: PhotoTask,
    local: List<OutboxItem>,
) {
    val questions by task.review.questions.collectAsStateWithLifecycle()
    if (task.locked || task.capture.camera || task.capture.choosing) return
    WaitingPhoto(local.filter { it.id in questions }) { item ->
        questions[item.id]?.let { marks -> DamageQuestion(task.full(item), marks) { task.answer(item, it) } }
    }
}

/** Shows the first photo that still waits for an answer, and checks the time while it does. */
@Composable
internal fun WaitingPhoto(
    asked: List<OutboxItem>,
    content: @Composable (OutboxItem) -> Unit,
) {
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(asked) {
        while (asked.isNotEmpty()) {
            now = System.currentTimeMillis()
            delay(CLOCK_MS)
        }
    }
    val item = asked.firstOrNull { it.awaitsAnswer(now) } ?: return
    key(item.id) { content(item) }
}

@Composable
internal fun DamageQuestion(
    photo: File,
    marks: List<DamageOval>,
    load: suspend (File, DamageOval) -> Cut? = ::cut,
    done: (List<DamageOval>) -> Unit,
) {
    // Saved, so that turning the phone halfway loses no answer.
    var at by rememberSaveable { mutableIntStateOf(0) }
    var confirmed by rememberSaveable { mutableStateOf(intArrayOf()) }
    // Starts afresh, because the same question comes back if the answer can't be stored.
    val finish = {
        val kept = confirmed.map { marks[it] }
        confirmed = intArrayOf()
        at = 0
        done(kept)
    }
    val answer: (Boolean) -> Unit = { real ->
        if (real) confirmed += at
        if (at < marks.lastIndex) at++ else finish()
    }
    GarageSheet(finish, title = stringResource(R.string.damage_question)) {
        if (marks.size > 1) {
            Text(
                stringResource(R.string.damage_question_count, "${at + 1}", "${marks.size}"),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        // A new key for every mark, so that no answer is given while the picture of the last one still shows.
        key(at) {
            val shown by produceState<Shown?>(null) { value = Shown(load(photo, marks[at])) }
            CloseUp(shown?.cut, marks[at])
            if (shown != null && shown?.cut == null) Text(stringResource(R.string.damage_no_picture))
            Action(R.string.damage_yes, enabled = shown?.cut != null, tag = "damage-yes") { answer(true) }
            Action(R.string.damage_no, Style.Secondary, shown != null, "damage-no") { answer(false) }
        }
    }
}

/** The close-up has been read, or could not be. */
private class Shown(
    val cut: Cut?,
)

internal class Cut(
    val picture: Bitmap,
    val area: Rect,
    val width: Int,
    val height: Int,
)

/** A square around the mark with enough of the car to recognise the place, or more where the whole mark needs it. */
internal fun closeUpArea(
    mark: DamageOval,
    width: Int,
    height: Int,
): Rect {
    val shortest = min(width, height)
    val reach = max(mark.radiusX, mark.radiusY) * width
    val side = (reach * SURROUNDINGS).roundToInt().coerceIn((shortest * LEAST).roundToInt(), shortest)
    val angle = mark.degrees * PI.toFloat() / 180
    val across = hypot(mark.radiusX * cos(angle), mark.radiusY * sin(angle)) * width
    val down = hypot(mark.radiusX * sin(angle), mark.radiusY * cos(angle)) * width
    val wide = max(side, ceil(across * 2 * EDGE).toInt()).coerceAtMost(width)
    val high = max(side, ceil(down * 2 * EDGE).toInt()).coerceAtMost(height)
    val left = (mark.x * width - wide / 2f).roundToInt().coerceIn(0, width - wide)
    val top = (mark.y * height - high / 2f).roundToInt().coerceIn(0, height - high)
    return Rect(left, top, left + wide, top + high)
}

private suspend fun cut(
    photo: File,
    mark: DamageOval,
): Cut? =
    withContext(Dispatchers.IO) {
        try {
            val decoder = BitmapRegionDecoder.newInstance(photo.path)
            try {
                val area = closeUpArea(mark, decoder.width, decoder.height)
                decoder.decodeRegion(area, null)?.let { Cut(it, area, decoder.width, decoder.height) }
            } finally {
                decoder.recycle()
            }
        } catch (_: IOException) {
            null
        }
    }

@Composable
private fun CloseUp(
    cut: Cut?,
    mark: DamageOval,
) {
    val label = stringResource(R.string.damage_question)
    Canvas(
        Modifier
            .fillMaxWidth()
            .aspectRatio(1f)
            .clip(Scale.corner)
            .semantics { contentDescription = label }
            .testTag("damage-close-up"),
    ) {
        if (cut == null) return@Canvas
        val scale = size.width / max(cut.area.width(), cut.area.height())
        val shown = Size(cut.area.width() * scale, cut.area.height() * scale)
        val corner = Offset((size.width - shown.width) / 2, (size.height - shown.height) / 2)
        drawImage(
            cut.picture.asImageBitmap(),
            dstOffset = IntOffset(corner.x.roundToInt(), corner.y.roundToInt()),
            dstSize = IntSize(shown.width.roundToInt(), shown.height.roundToInt()),
        )
        val middle =
            corner + Offset((mark.x * cut.width - cut.area.left) * scale, (mark.y * cut.height - cut.area.top) * scale)
        val across = mark.radiusX * cut.width * scale
        val down = mark.radiusY * cut.width * scale
        val line = Scale.strokeStrong.toPx() * 2
        val dashes = PathEffect.dashPathEffect(floatArrayOf(line * 4, line * 3))
        rotate(mark.degrees, middle) {
            for ((colour, width) in listOf(MarkColors.edge to line * 2, MarkColors.line to line)) {
                drawOval(
                    color = colour,
                    topLeft = Offset(middle.x - across, middle.y - down),
                    size = Size(across * 2, down * 2),
                    style = Stroke(width, pathEffect = dashes),
                )
            }
        }
    }
}

/** How much wider than the mark the close-up is, and its smallest share of the photo. */
private const val SURROUNDINGS = 5f
private const val LEAST = .4f

/** Room for the line itself where the mark is as wide as the close-up. */
private const val EDGE = 1.05f

private const val CLOCK_MS = 1_000L

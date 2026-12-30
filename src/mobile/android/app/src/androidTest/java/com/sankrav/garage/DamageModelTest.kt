package com.sankrav.garage

import android.content.ContextWrapper
import android.graphics.Bitmap
import androidx.core.graphics.createBitmap
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.damage.DamageDrawing
import com.sankrav.garage.core.damage.DamageGeometry
import com.sankrav.garage.core.damage.DamageInput
import com.sankrav.garage.core.damage.DamageModel
import com.sankrav.garage.core.damage.DamageModels
import com.sankrav.garage.core.damage.DamageOutput
import com.sankrav.garage.core.damage.DamageReview
import com.sankrav.garage.core.damage.DamageUnavailable
import com.sankrav.garage.core.damage.LiteRtDamageModels
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.io.IOException
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.math.abs

/** Whatever fails while the model loads or runs, the photo stays usable and no native memory stays open. */
class DamageModelTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val notes = "damage-gpu-" + UUID.randomUUID()

    /** The real app remembers there whether this phone's GPU works. */
    private val app =
        object : ContextWrapper(context) {
            override fun getSharedPreferences(
                name: String,
                mode: Int,
            ) = context.getSharedPreferences(notes, mode)
        }
    private val photo = createBitmap(400, 300)
    private val models = Models()
    private val detector = DamageDetector(app, models, leastMemory = 0)

    @After
    fun forget() {
        context.deleteSharedPreferences(notes)
    }

    @Test
    fun aGpuThatAgreesIsKept() =
        runBlocking {
            detector.warm()
            assertEquals(1, detector.detect(photo).ovals.size)
            assertTrue(detector.onGpu)
            assertEquals(listOf(true), models.open())
        }

    @Test
    fun aGpuThatFindsSomethingElseIsNotUsed() =
        runBlocking {
            models.shift = 30
            detector.warm()
            assertEquals(1, detector.detect(photo).ovals.size)
            assertFalse(detector.onGpu)
            assertEquals(listOf(false), models.open())
        }

    @Test
    fun aFailureDuringTheComparisonClosesBothModels() =
        runBlocking {
            models.failing = { gpu, _ -> gpu }
            assertEquals(1, detector.detect(photo).ovals.size)
            assertEquals(listOf(false), models.open())
        }

    @Test
    fun aGpuThatStopsWorkingIsReplacedForTheSamePhoto() =
        runBlocking {
            detector.warm()
            models.failing = { gpu, _ -> gpu }
            assertEquals(1, detector.detect(photo).ovals.size)
            assertFalse(detector.onGpu)
            assertEquals(listOf(false), models.open())
        }

    @Test
    fun repeatedFailuresKeepNothingOpenAndLeaveThePhotoUnmarked() =
        runBlocking {
            models.failing = { _, _ -> true }
            repeat(3) { detector.warm() }
            assertTrue(models.open().isEmpty())
            assertThrows(DamageUnavailable::class.java) { runBlocking { detector.detect(photo) } }
            assertTrue(detector.sure(photo).isEmpty())
            assertTrue(models.open().isEmpty())
            models.failing = { _, _ -> false }
            assertEquals(1, detector.detect(photo).ovals.size)
        }

    /** The photo is tried again every time the app opens, so this must end even though the first check had passed. */
    @Test
    fun aGpuThatEndsTheAppTwiceIsGivenUp() =
        runBlocking {
            detector.warm()
            assertTrue(detector.onGpu)
            models.ending = { gpu, run -> gpu && run == 1 }
            repeat(2) {
                val opened = DamageDetector(app, models, leastMemory = 0)
                opened.warm()
                assertTrue(opened.onGpu)
                assertThrows(Ended::class.java) { runBlocking { opened.detect(photo) } }
            }
            val opened = DamageDetector(app, models, leastMemory = 0)
            opened.warm()
            assertEquals(1, opened.detect(photo).ovals.size)
            assertFalse(opened.onGpu)
        }

    @Test
    fun aNewPhotoGoesBeforeTheRestOfASecondLook() =
        runBlocking {
            detector.warm()
            val looking = CountDownLatch(1)
            val taken = CountDownLatch(1)
            models.failing = { _, _ ->
                looking.countDown()
                assertTrue(taken.await(10, TimeUnit.SECONDS))
                false
            }
            val done = CopyOnWriteArrayList<String>()
            val look =
                launch(Dispatchers.IO) {
                    detector.possible(photo, emptyList())
                    done += "second look"
                }
            withContext(Dispatchers.IO) { assertTrue(looking.await(10, TimeUnit.SECONDS)) }
            val next =
                launch(Dispatchers.IO) {
                    detector.detect(photo)
                    done += "new photo"
                }
            // Long enough to get in line behind the pass that runs now.
            delay(300)
            taken.countDown()
            joinAll(look, next)
            assertEquals(listOf("new photo", "second look"), done)
        }

    @Test
    fun drawingAgainKeepsTheFirstMarksEvenIfTheModelFailsThen() =
        reviewed { review, row, raw ->
            val first = copy()
            review.mark(first, row)
            val sure = detector.detect(photo).ovals
            // The second look finds something in another place.
            models.moved = 35
            checkNotNull(review.look(row, raw))()
            val asked = review.questions.value.getValue(row.id)
            assertTrue(review.confirm(row.id, asked))
            assertFalse(review.confirm(row.id, asked))
            models.failing = { _, _ -> true }
            val second = copy()
            review.mark(second, row)
            assertTrue(second.sameAs(copy().also { DamageDrawing.draw(it, sure + asked) }))
            assertFalse(second.sameAs(first))
        }

    @Test
    fun damageMissedByAFailedFirstCheckIsAskedAbout() =
        reviewed { review, row, raw ->
            models.failing = { _, _ -> true }
            val first = copy()
            review.mark(first, row)
            assertTrue(first.sameAs(copy()))
            models.failing = { _, _ -> false }
            val missed = detector.detect(photo).ovals.single()
            checkNotNull(review.look(row, raw))()
            val asked = review.questions.value.getValue(row.id)
            assertTrue(asked.any { abs(it.x - missed.x) <= it.radiusX && abs(it.y - missed.y) * photo.height <= it.radiusY * photo.width })
        }

    private fun copy() = checkNotNull(photo.copy(Bitmap.Config.ARGB_8888, true))

    private fun reviewed(block: suspend (DamageReview, OutboxItem, File) -> Unit) =
        runBlocking {
            val raw = File(context.cacheDir, notes)
            val row = OutboxItem("a", "owner", "member", "job", OutboxType.PHOTO, OutboxState.PREPARING, 0, photoKind = "Damage")
            try {
                raw.outputStream().use { photo.compress(Bitmap.CompressFormat.JPEG, 90, it) }
                block(DamageReview(detector), row, raw)
            } finally {
                raw.delete()
            }
        }

    /** The real file, on the processor that every phone has. */
    @Test
    fun thePackagedModelFindsTheDrawnScratches() {
        val output = LiteRtDamageModels(context).load(gpu = false).use { it.run(DamageInput.scratches()) }
        val oval = DamageGeometry.ovals(output, DamageInput.SIZE, DamageInput.SIZE, .8f).single()
        assertEquals(.58f, oval.x, .06f)
        assertEquals(.5f, oval.y, .06f)
    }

    private class Models : DamageModels {
        private val loaded = mutableListOf<Model>()
        var failing: (gpu: Boolean, run: Int) -> Boolean = { _, _ -> false }

        /** Stands for a driver that ends the whole app: nothing in the app can react to it. */
        var ending: (gpu: Boolean, run: Int) -> Boolean = { _, _ -> false }

        /** How far off the GPU's marks are. */
        var shift = 0

        /** How far from the usual place all marks are. */
        var moved = 0

        fun open() = loaded.filter { it.closed == 0 }.map { it.gpu }.also { assertTrue(loaded.all { model -> model.closed <= 1 }) }

        override fun load(gpu: Boolean) =
            Model(gpu, { moved + if (gpu) shift else 0 }) {
                if (ending(gpu, it)) throw Ended()
                failing(gpu, it)
            }.also { loaded += it }
    }

    private class Ended : Error()

    private class Model(
        override val gpu: Boolean,
        private val shift: () -> Int,
        private val fails: (Int) -> Boolean,
    ) : DamageModel {
        var closed = 0
        private var runs = 0

        override fun run(input: FloatArray): DamageOutput {
            if (fails(runs++)) throw DamageUnavailable(IOException())
            val size = DamageOutput.MASK
            val masks = FloatArray(size * size) { if (it % size - shift() in 20..40 && it / size in 20..40) 5f else -5f }
            return DamageOutput(FloatArray(DamageOutput.CLASSES) { 2f }, masks)
        }

        override fun close() {
            closed++
        }
    }
}

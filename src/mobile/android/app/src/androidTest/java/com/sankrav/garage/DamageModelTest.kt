package com.sankrav.garage

import android.content.ContextWrapper
import androidx.core.graphics.createBitmap
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.damage.DamageGeometry
import com.sankrav.garage.core.damage.DamageInput
import com.sankrav.garage.core.damage.DamageModel
import com.sankrav.garage.core.damage.DamageModels
import com.sankrav.garage.core.damage.DamageOutput
import com.sankrav.garage.core.damage.DamageUnavailable
import com.sankrav.garage.core.damage.LiteRtDamageModels
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException
import java.util.UUID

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
            detector.mark(photo, "Damage")
            assertTrue(models.open().isEmpty())
            models.failing = { _, _ -> false }
            assertEquals(1, detector.detect(photo).ovals.size)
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

        /** How far off the GPU's marks are. */
        var shift = 0

        fun open() = loaded.filter { it.closed == 0 }.map { it.gpu }.also { assertTrue(loaded.all { model -> model.closed <= 1 }) }

        override fun load(gpu: Boolean) = Model(gpu, if (gpu) shift else 0) { failing(gpu, it) }.also { loaded += it }
    }

    private class Model(
        override val gpu: Boolean,
        private val shift: Int,
        private val fails: (Int) -> Boolean,
    ) : DamageModel {
        var closed = 0
        private var runs = 0

        override fun run(input: FloatArray): DamageOutput {
            if (fails(runs++)) throw DamageUnavailable(IOException())
            val size = DamageOutput.MASK
            val masks = FloatArray(size * size) { if (it % size - shift in 20..40 && it / size in 20..40) 5f else -5f }
            return DamageOutput(FloatArray(DamageOutput.CLASSES) { 2f }, masks)
        }

        override fun close() {
            closed++
        }
    }
}

package com.sankrav.garage.core.damage

import android.app.ActivityManager
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.Build
import android.os.SystemClock
import androidx.core.content.edit
import com.google.ai.edge.litert.Accelerator
import com.google.ai.edge.litert.CompiledModel
import com.google.ai.edge.litert.LiteRtException
import com.google.ai.edge.litert.TensorBuffer
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.withContext
import java.io.File
import java.util.concurrent.Executors
import kotlin.math.abs
import kotlin.math.min
import kotlin.math.roundToInt

/** The ovals for one photo, with its size and how long the model took. */
internal data class DamageResult(
    val ovals: List<DamageOval>,
    val width: Int,
    val height: Int,
    val millis: Long,
)

internal class DamageUnavailable(
    cause: Throwable,
) : Exception("Damage model could not run", cause)

/**
 * Marks visible damage on the phone. No photo leaves it. The model is part of development builds that include the file.
 * It runs on the GPU where [DamageGpu] found that safe, and on the CPU everywhere else.
 */
internal class DamageDetector(
    private val app: Context,
    private val threads: Int = THREADS,
) {
    private val worker = Executors.newSingleThreadExecutor { Thread(it, "damage") }.asCoroutineDispatcher()
    private val gpu = DamageGpu(app)
    private var engine: Engine? = null

    /** Whether the last photo was checked on the GPU. */
    val onGpu get() = engine?.gpu == true

    val included: Boolean by lazy {
        app.assets
            .list(FOLDER)
            .orEmpty()
            .contains(FILE)
    }

    /** Phones sold with 6 GB report a little less. */
    val supported: Boolean by lazy {
        val manager = app.getSystemService(ActivityManager::class.java)
        val memory = ActivityManager.MemoryInfo().also(manager::getMemoryInfo)
        !manager.isLowRamDevice && memory.totalMem >= MIN_MEMORY
    }

    /** Only categories that show the outside of the car. The names are those of the photo upload. */
    fun covers(kind: String?) = kind == "Damage" || kind == "Outside"

    fun checks(kind: String?) = covers(kind) && included && supported

    /**
     * Draws the sure ovals and those a person [confirmed] into [photo], which must be mutable. A failed check leaves
     * out the sure ones, so the photo can still be sent.
     */
    suspend fun mark(
        photo: Bitmap,
        kind: String?,
        confirmed: List<DamageOval> = emptyList(),
    ) {
        if (!checks(kind)) return
        val sure =
            try {
                detect(photo).ovals
            } catch (_: DamageUnavailable) {
                // The photo matters more than its marks.
                emptyList()
            }
        DamageDrawing.draw(photo, sure + confirmed)
    }

    /** Loads the model before the first photo. The first run is slower than the rest, so it is spent on an empty picture. */
    suspend fun warm() {
        if (!included || !supported) return
        withContext(worker) {
            if (engine != null) return@withContext
            try {
                engine = start().also { it.run(DamageInput.empty()) }
            } catch (_: LiteRtException) {
                // The first photo tries again.
            }
        }
    }

    suspend fun detect(photo: Bitmap): DamageResult =
        working {
            val input = DamageInput.from(photo)
            if (engine == null) engine = start()
            val started = SystemClock.elapsedRealtime()
            val output = run(input)
            val millis = SystemClock.elapsedRealtime() - started
            DamageResult(DamageGeometry.ovals(output, photo.width, photo.height, THRESHOLD), photo.width, photo.height, millis)
        }

    /**
     * Marks that are too unsure to draw without asking: weaker ones in the whole photo, and clear ones that only show
     * in one of four enlarged, overlapping parts. Both limits come from the exam photos of the training project.
     */
    suspend fun possible(photo: Bitmap): List<DamageOval> =
        working {
            if (engine == null) engine = start()
            val whole = run(DamageInput.from(photo))
            val sure = DamageGeometry.ovals(whole, photo.width, photo.height, THRESHOLD)
            val far = 1 - SHARE
            val parts =
                listOf(0f to 0f, far to 0f, 0f to far, far to far).map { (left, top) ->
                    DamagePart(run(DamageInput.from(photo, left, top, SHARE)), PART_THRESHOLD, left, top, SHARE)
                }
            DamageGeometry.possible(parts + DamagePart(whole, WEAK_THRESHOLD), sure, photo.width, photo.height, MOST_QUESTIONS)
        }

    private suspend fun <T> working(block: () -> T): T =
        withContext(worker) {
            try {
                block()
            } catch (failure: LiteRtException) {
                engine?.close()
                engine = null
                throw DamageUnavailable(failure)
            }
        }

    private fun start(): Engine {
        if (gpu.allowed()) {
            try {
                val engine = Engine(app, threads, gpu = true)
                if (gpu.passed() || agrees(engine)) return engine.also { gpu.pass() }
                engine.close()
            } catch (_: LiteRtException) {
                // This phone's GPU can't run the model.
            }
            gpu.refuse()
        }
        return Engine(app, threads, gpu = false)
    }

    /** A GPU that stops working gets no second chance, but the photo does. */
    private fun run(input: FloatArray): DamageOutput {
        val current = checkNotNull(engine)
        return try {
            current.run(input)
        } catch (failure: LiteRtException) {
            if (!current.gpu) throw failure
            gpu.refuse()
            current.close()
            engine = null
            start().also { engine = it }.run(input)
        }
    }

    /** Both must draw the same ovals on the check photo that comes with the model. */
    private fun agrees(engine: Engine): Boolean {
        val photo = app.assets.open("$FOLDER/$CHECK").use(BitmapFactory::decodeStream) ?: return false
        val input = DamageInput.from(photo)
        val ovals = { output: DamageOutput -> DamageGeometry.ovals(output, photo.width, photo.height, THRESHOLD) }
        val expected = Engine(app, threads, gpu = false).use { ovals(it.run(input)) }
        val found = ovals(engine.run(input))
        return expected.isNotEmpty() && expected.size == found.size && expected.all { oval -> found.any { it.near(oval) } }
    }

    private fun DamageOval.near(other: DamageOval) =
        maxOf(abs(x - other.x), abs(y - other.y), abs(radiusX - other.radiusX), abs(radiusY - other.radiusY)) < CLOSE

    private class Engine(
        app: Context,
        threads: Int,
        val gpu: Boolean,
    ) : AutoCloseable {
        private val options =
            if (gpu) {
                CompiledModel.Options(Accelerator.GPU).apply {
                    // The phone's compiled GPU steps are kept, so that only the first start is slow.
                    val kept = File(app.codeCacheDir, FOLDER).apply { mkdirs() }
                    gpuOptions =
                        CompiledModel.GpuOptions(
                            precision = CompiledModel.GpuOptions.Precision.FP16,
                            serializationDir = kept.path,
                            modelCacheKey = "$FILE-${app.packageManager.getPackageInfo(app.packageName, 0).lastUpdateTime}",
                            serializeProgramCache = true,
                        )
                }
            } else {
                CompiledModel.Options(Accelerator.CPU).apply { cpuOptions = CompiledModel.CpuOptions(numThreads = threads) }
            }
        private val model = CompiledModel.create(app.assets, "$FOLDER/$FILE", options)
        private val inputs: List<TensorBuffer> = model.createInputBuffers()
        private val outputs: List<TensorBuffer> = model.createOutputBuffers()

        fun run(input: FloatArray): DamageOutput {
            inputs[0].writeFloat(input)
            model.run(inputs, outputs)
            return DamageOutput(scores = outputs[1].readFloat(), masks = outputs[2].readFloat())
        }

        override fun close() {
            (inputs + outputs).forEach { it.close() }
            model.close()
        }
    }

    private companion object {
        const val FOLDER = "damage"
        const val FILE = "damage-fp16.tflite"
        const val CHECK = "check.jpg"
        const val CLOSE = .05f
        const val THRESHOLD = .30f
        const val WEAK_THRESHOLD = .20f
        const val PART_THRESHOLD = .50f
        const val SHARE = 1 / 1.3f
        const val MOST_QUESTIONS = 3
        const val THREADS = 4
        const val MIN_MEMORY = 5_000_000_000L
    }
}

/**
 * Remembers whether this phone's GPU can run the model. A driver can also end the whole app, so every try is noted
 * before it starts, and two unfinished tries count as a no. A new app or Android version starts afresh.
 */
private class DamageGpu(
    app: Context,
) {
    private val notes = app.getSharedPreferences("damage-gpu", Context.MODE_PRIVATE)

    init {
        val version = "${app.packageManager.getPackageInfo(app.packageName, 0).lastUpdateTime} ${Build.FINGERPRINT}"
        if (notes.getString(VERSION, null) != version) notes.edit(commit = true) { clear().putString(VERSION, version) }
    }

    fun passed() = notes.getBoolean(PASSED, false)

    fun allowed(): Boolean {
        val tries = notes.getInt(TRIES, 0)
        if (!passed() && tries < MOST_TRIES) notes.edit(commit = true) { putInt(TRIES, tries + 1) }
        return passed() || tries < MOST_TRIES
    }

    fun pass() = notes.edit { putBoolean(PASSED, true) }

    fun refuse() = notes.edit(commit = true) { putBoolean(PASSED, false).putInt(TRIES, MOST_TRIES) }

    private companion object {
        const val VERSION = "version"
        const val PASSED = "passed"
        const val TRIES = "tries"
        const val MOST_TRIES = 2
    }
}

/** Resizes exactly as in training: straight to a square, bilinear, half-pixel centres, no smoothing. */
internal object DamageInput {
    const val SIZE = 312
    private val mean = floatArrayOf(.485f, .456f, .406f)
    private val deviation = floatArrayOf(.229f, .224f, .225f)

    fun empty() = FloatArray(SIZE * SIZE * mean.size)

    /** The place and [share] of the part to read are fractions of the width and height. */
    fun from(
        photo: Bitmap,
        left: Float = 0f,
        top: Float = 0f,
        share: Float = 1f,
    ): FloatArray {
        val width = (photo.width * share).roundToInt().coerceIn(1, photo.width)
        val height = (photo.height * share).roundToInt().coerceIn(1, photo.height)
        val startX = (photo.width * left).roundToInt().coerceAtMost(photo.width - width)
        val startY = (photo.height * top).roundToInt().coerceAtMost(photo.height - height)
        val upper = IntArray(width)
        val lower = IntArray(width)
        val result = FloatArray(SIZE * SIZE * mean.size)
        var at = 0
        for (y in 0 until SIZE) {
            val sy = ((y + .5f) * height / SIZE - .5f).coerceIn(0f, height - 1f)
            val above = sy.toInt()
            photo.getPixels(upper, 0, width, startX, startY + above, width, 1)
            photo.getPixels(lower, 0, width, startX, startY + min(above + 1, height - 1), width, 1)
            for (x in 0 until SIZE) {
                val sx = ((x + .5f) * width / SIZE - .5f).coerceIn(0f, width - 1f)
                val before = sx.toInt()
                val after = min(before + 1, width - 1)
                for (channel in mean.indices) {
                    val shift = 16 - 8 * channel
                    val first = mix(upper[before], upper[after], shift, sx - before)
                    val second = mix(lower[before], lower[after], shift, sx - before)
                    val value = first + (second - first) * (sy - above)
                    result[at++] = (value / 255f - mean[channel]) / deviation[channel]
                }
            }
        }
        return result
    }

    private fun mix(
        first: Int,
        second: Int,
        shift: Int,
        part: Float,
    ): Float {
        val a = (first shr shift and 0xff).toFloat()
        return a + ((second shr shift and 0xff) - a) * part
    }
}

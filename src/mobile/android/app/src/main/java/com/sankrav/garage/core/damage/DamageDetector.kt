package com.sankrav.garage.core.damage

import android.app.ActivityManager
import android.content.Context
import android.graphics.Bitmap
import android.os.Build
import android.os.SystemClock
import androidx.core.content.edit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.withContext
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

/**
 * Marks visible damage on the phone. No photo leaves it for this.
 * It runs on the GPU where [DamageGpu] found that safe, and on the CPU everywhere else.
 */
internal class DamageDetector(
    private val app: Context,
    private val models: DamageModels = LiteRtDamageModels(app),
    private val leastMemory: Long = MIN_MEMORY,
) {
    private val worker = Executors.newSingleThreadExecutor { Thread(it, "damage") }.asCoroutineDispatcher()
    private val gpu = DamageGpu(app)
    private var engine: DamageModel? = null

    /** Whether the last photo was checked on the GPU. */
    val onGpu get() = engine?.gpu == true

    /** Phones sold with 6 GB report a little less. */
    val supported: Boolean by lazy {
        val manager = app.getSystemService(ActivityManager::class.java)
        val memory = ActivityManager.MemoryInfo().also(manager::getMemoryInfo)
        !manager.isLowRamDevice && memory.totalMem >= leastMemory
    }

    /** Only categories that show the outside of the car. The names are those of the photo upload. */
    fun covers(kind: String?) = kind == "Damage" || kind == "Outside"

    fun checks(kind: String?) = covers(kind) && supported

    /** The marks to draw without asking. A failed check finds none, because the photo matters more than its marks. */
    suspend fun sure(photo: Bitmap): List<DamageOval> =
        try {
            detect(photo).ovals
        } catch (_: DamageUnavailable) {
            emptyList()
        }

    /** Loads the model before the first photo. The first run is slower than the rest, so it is spent on an empty picture. */
    suspend fun warm() {
        if (!supported) return
        try {
            working { if (engine == null) run(DamageInput.empty()) }
        } catch (_: DamageUnavailable) {
            // The first photo tries again.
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
     * Damage that is already [drawn] is left out.
     */
    suspend fun possible(
        photo: Bitmap,
        drawn: List<DamageOval>,
    ): List<DamageOval> =
        withContext(Dispatchers.Default) {
            val far = 1 - SHARE
            val parts =
                listOf(0f to 0f, far to 0f, 0f to far, far to far).map { (left, top) ->
                    DamagePart(pass(DamageInput.from(photo, left, top, SHARE)), PART_THRESHOLD, left, top, SHARE)
                }
            val whole = DamagePart(pass(DamageInput.from(photo)), WEAK_THRESHOLD)
            DamageGeometry.possible(parts + whole, drawn, photo.width, photo.height, MOST_QUESTIONS)
        }

    /** One at a time, so that a photo that is taken meanwhile doesn't wait for the whole second look. */
    private suspend fun pass(input: FloatArray) = working { run(input) }

    private suspend fun <T> working(block: () -> T): T =
        withContext(worker) {
            try {
                block()
            } catch (failure: DamageUnavailable) {
                engine?.close()
                engine = null
                throw failure
            }
        }

    private fun start(): DamageModel {
        if (gpu.allowed()) {
            gpuModel()?.let { return it }
            gpu.refuse()
        }
        return models.load(gpu = false)
    }

    /** Null when this phone's GPU can't run the model or can't be checked. Nothing stays open then. */
    private fun gpuModel(): DamageModel? {
        var kept = false
        var candidate: DamageModel? = null
        try {
            gpu.starting()
            candidate = models.load(gpu = true)
            kept = gpu.passed() || agrees(candidate)
            if (kept) gpu.pass()
            gpu.finished()
            return candidate.takeIf { kept }
        } catch (_: DamageUnavailable) {
            return null
        } finally {
            if (!kept) candidate?.close()
        }
    }

    /** A GPU that stops working gets no second chance, but the photo does. */
    private fun run(input: FloatArray): DamageOutput {
        val current = engine ?: start().also { engine = it }
        return try {
            if (current.gpu) gpu.starting()
            current.run(input).also { if (current.gpu) gpu.finished() }
        } catch (failure: DamageUnavailable) {
            if (!current.gpu) throw failure
            gpu.refuse()
            engine = null
            current.close()
            start().also { engine = it }.run(input)
        }
    }

    /** Both must find the drawn scratches in the same place. */
    private fun agrees(candidate: DamageModel): Boolean {
        val input = DamageInput.scratches()
        val ovals = { output: DamageOutput -> DamageGeometry.ovals(output, DamageInput.SIZE, DamageInput.SIZE, THRESHOLD) }
        val expected = models.load(gpu = false).use { ovals(it.run(input)) }
        val found = ovals(candidate.run(input))
        return expected.isNotEmpty() && expected.size == found.size && expected.all { oval -> found.any { it.near(oval) } }
    }

    private fun DamageOval.near(other: DamageOval) =
        maxOf(abs(x - other.x), abs(y - other.y), abs(radiusX - other.radiusX), abs(radiusY - other.radiusY)) < CLOSE

    private companion object {
        const val CLOSE = .05f
        const val THRESHOLD = .30f
        const val WEAK_THRESHOLD = .20f
        const val PART_THRESHOLD = .50f
        const val SHARE = 1 / 1.3f
        const val MOST_QUESTIONS = 3
        const val MIN_MEMORY = 5_000_000_000L
    }
}

/**
 * Remembers whether this phone's GPU can run the model. A driver can also end the whole app, and a photo that did so
 * is tried again when the app opens. So all work is noted before it starts, and work left unfinished twice counts as
 * a no, whatever succeeds in between. A new app or Android version starts afresh.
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

    fun allowed() = unfinished() < MOST_UNFINISHED

    fun starting() = notes.edit(commit = true) { putInt(UNFINISHED, unfinished() + 1) }

    fun finished() = notes.edit { putInt(UNFINISHED, unfinished() - 1) }

    fun pass() = notes.edit { putBoolean(PASSED, true) }

    fun refuse() = notes.edit(commit = true) { putBoolean(PASSED, false).putInt(UNFINISHED, MOST_UNFINISHED) }

    private fun unfinished() = notes.getInt(UNFINISHED, 0)

    private companion object {
        const val VERSION = "version"
        const val PASSED = "passed"
        const val UNFINISHED = "unfinished"
        const val MOST_UNFINISHED = 2
    }
}

/** Resizes exactly as in training: straight to a square, bilinear, half-pixel centres, no smoothing. */
internal object DamageInput {
    const val SIZE = 312
    private val mean = floatArrayOf(.485f, .456f, .406f)
    private val deviation = floatArrayOf(.229f, .224f, .225f)

    fun empty() = FloatArray(SIZE * SIZE * mean.size)

    /** A light panel with dark scratches, drawn here so that no photo has to come with the app. The model is sure of them. */
    fun scratches(): FloatArray {
        val shade = IntArray(SIZE * SIZE) { 190 - (it % SIZE + it / SIZE) / 8 }
        for (line in 0 until 30) {
            val start = 110 + line * 37 % 40
            val dark = 60 + line * 29 % 60
            for (x in start until start + 40 + line * 53 % 70) shade[(100 + line * 3 + (x - start) / 8) * SIZE + x] = dark
        }
        return FloatArray(SIZE * SIZE * mean.size) { normal(shade[it / mean.size].toFloat(), it % mean.size) }
    }

    private fun normal(
        value: Float,
        channel: Int,
    ) = (value / 255f - mean[channel]) / deviation[channel]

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
                    result[at++] = normal(value, channel)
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

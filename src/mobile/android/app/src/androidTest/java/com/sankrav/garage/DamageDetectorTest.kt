package com.sankrav.garage

import android.graphics.BitmapFactory
import android.os.Build
import android.os.Bundle
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.damage.DamageReview
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.photos.PhotoProcessor
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import kotlin.system.measureTimeMillis

/**
 * Times the bundled model on a real phone and reports its ovals, to compare them with the training project. Put photos in
 * src/androidTest/assets/damage-photos, which is not checked in, and run `am instrument -r` to see the reports.
 * Without photos there is nothing to test.
 */
@RunWith(AndroidJUnit4::class)
class DamageDetectorTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val photos = instrumentation.context.assets

    @Test
    fun marksEveryPhoto() =
        runBlocking {
            val names = photos.list("damage-photos").orEmpty()
            val detector = DamageDetector(instrumentation.targetContext)
            assumeTrue(detector.supported && names.isNotEmpty())
            report("phone " + Build.MODEL + " API " + Build.VERSION.SDK_INT)
            for (name in names) {
                val photo = photos.open("damage-photos/$name").use(BitmapFactory::decodeStream)
                val started = System.nanoTime()
                val result = detector.detect(photo)
                val total = (System.nanoTime() - started) / 1_000_000
                val ovals = result.ovals.joinToString(",") { "[${it.x},${it.y},${it.radiusX},${it.radiusY},${it.degrees}]" }
                report("""{"photo":"$name","model":${result.millis},"total":$total,"gpu":${detector.onGpu},"ovals":[$ovals]}""")
                val asked = System.nanoTime()
                val possible = detector.possible(photo, result.ovals)
                report("""{"photo":"$name","second look":${(System.nanoTime() - asked) / 1_000_000},"possible":"$possible"}""")
            }
        }

    @Test
    fun loadingAheadSavesTimeOnTheFirstPhoto() =
        runBlocking {
            val name = photos.list("damage-photos").orEmpty().firstOrNull()
            val app = instrumentation.targetContext
            assumeTrue(DamageDetector(app).supported && name != null)
            val photo = photos.open("damage-photos/$name").use(BitmapFactory::decodeStream)
            val cold = DamageDetector(app)
            val loaded = DamageDetector(app)
            val first = measureTimeMillis { cold.detect(photo) }
            val warming = measureTimeMillis { loaded.warm() }
            val after = measureTimeMillis { loaded.detect(photo) }
            report("first photo cold $first ms, loading $warming ms, first photo after loading $after ms")
            assertEquals(cold.detect(photo).ovals, loaded.detect(photo).ovals)
        }

    /** Run with `-e keep true` to leave the pictures in the cache folder for a look. */
    @Test
    fun uploadsThePhotoWithItsOvals() =
        runBlocking {
            val names = photos.list("damage-photos").orEmpty()
            val app = instrumentation.targetContext
            val detector = DamageDetector(app)
            assumeTrue(detector.supported && names.isNotEmpty())
            val processor = PhotoProcessor(app, DamageReview(detector))
            val folder = File(app.cacheDir, "damage-check").apply { mkdirs() }
            try {
                for (name in names) {
                    val raw = File(folder, "raw")
                    photos.open("damage-photos/$name").use { input -> raw.outputStream().use(input::copyTo) }
                    val found = detector.detect(BitmapFactory.decodeFile(raw.path)).ovals.isNotEmpty()
                    val plain = processor.prepare(item(name, "Inside"), raw, File(folder, "plain"), File(folder, "small"))
                    val started = System.nanoTime()
                    val sent = processor.prepare(item(name, "Damage"), raw, File(folder, "full-$name"), File(folder, "preview-$name"))
                    report("$name found $found total " + (System.nanoTime() - started) / 1_000_000)
                    assertEquals(name, found, sent.sha256Hex != plain.sha256Hex)
                }
            } finally {
                if (InstrumentationRegistry.getArguments().getString("keep") == null) folder.deleteRecursively()
            }
        }

    private fun item(
        id: String,
        kind: String,
    ) = OutboxItem(
        id = id,
        ownerKey = "owner",
        memberId = "member",
        jobId = "job",
        itemType = OutboxType.PHOTO,
        state = OutboxState.PREPARING,
        createdAtEpochMs = 1L,
        photoKind = kind,
        takenAtIso = "2026-01-02T09:00:00Z",
        gallery = true,
    )

    private fun report(line: String) = instrumentation.sendStatus(0, Bundle().apply { putString("damage", line) })
}

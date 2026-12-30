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
 * Times the bundled model on a real phone and reports its ovals, to compare them with the training project. Reads photos
 * from the app's own folder on the phone, because none may be part of a build, and does nothing without them. Run
 * `am instrument -r` to see the reports.
 */
@RunWith(AndroidJUnit4::class)
class DamageDetectorTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val folder = instrumentation.targetContext.getExternalFilesDir("damage-photos")
    private val photos = folder?.listFiles().orEmpty().sorted()

    private fun assumePhotos(detector: DamageDetector) {
        assumeTrue("This device has too little memory for the model", detector.supported)
        assumeTrue("No photos in $folder", photos.isNotEmpty())
    }

    private fun open(photo: File) = checkNotNull(BitmapFactory.decodeFile(photo.path))

    @Test
    fun marksEveryPhoto() =
        runBlocking {
            val detector = DamageDetector(instrumentation.targetContext)
            assumePhotos(detector)
            report("phone " + Build.MODEL + " API " + Build.VERSION.SDK_INT)
            for (source in photos) {
                val name = source.name
                val photo = open(source)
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
            val app = instrumentation.targetContext
            assumePhotos(DamageDetector(app))
            val photo = open(photos.first())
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
            val app = instrumentation.targetContext
            val detector = DamageDetector(app)
            assumePhotos(detector)
            val processor = PhotoProcessor(app, DamageReview(detector))
            val folder = File(app.cacheDir, "damage-check").apply { mkdirs() }
            try {
                for (source in photos) {
                    val name = source.name
                    val raw = source.copyTo(File(folder, "raw"), overwrite = true)
                    val found = detector.detect(open(raw)).ovals.isNotEmpty()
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

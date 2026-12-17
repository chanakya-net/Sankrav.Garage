package com.sankrav.garage

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.core.graphics.createBitmap
import androidx.exifinterface.media.ExifInterface
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.photos.PhotoProcessor
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.security.MessageDigest
import java.util.UUID

internal class PhotoProcessorTest {
    @Test
    fun bakesOrientationStripsMetadataAndRebuildsFromPrivateInput() =
        runTest {
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val processor = PhotoProcessor(context)
            val directory = File(context.cacheDir, UUID.randomUUID().toString())
            val raw = File(directory, "original.raw")
            val full = File(directory, "full.jpg")
            val preview = File(directory, "preview.jpg")
            assertTrue(directory.mkdir())
            try {
                writeRotated(raw)
                val item =
                    OutboxItem(
                        "photo",
                        "owner",
                        "member",
                        "job",
                        OutboxType.PHOTO,
                        OutboxState.PREPARING,
                        1L,
                        takenAtIso = "2026-01-02T09:00:00Z",
                        gallery = true,
                        latitude = 15.0,
                        longitude = 30.0,
                    )
                val result = processor.prepare(item, raw, full, preview)
                assertEquals(600, result.width)
                assertEquals(900, result.height)
                assertEquals("2025-12-01T09:00:00Z", result.takenAtIso)
                assertEquals("None", result.locationSource)
                assertNull(result.latitude)
                assertEquals(full.length().toInt(), result.bytes)
                assertEquals(MessageDigest.getInstance("SHA-256").digest(full.readBytes()).toHexString(), result.sha256Hex)
                assertEquals(480, BitmapFactory.decodeFile(preview.path).height)
                assertTrue(preview.length() in 1..204_800L)
                assertNull(ExifInterface(full).getAttribute(ExifInterface.TAG_DATETIME_ORIGINAL))
                assertNull(ExifInterface(preview).getAttribute(ExifInterface.TAG_DATETIME_ORIGINAL))
                assertTrue(preview.delete())
                assertEquals(result, processor.prepare(item, raw, full, preview))
                assertTrue(preview.exists())
                assertFalse(directory.listFiles().orEmpty().any { it.name.endsWith(".tmp") })
            } finally {
                directory.deleteRecursively()
            }
        }

    @Test
    fun outputWriteFailureIsStorageNotAnUnreadableInput() =
        runTest {
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val directory = File(context.cacheDir, UUID.randomUUID().toString())
            val raw = File(directory, "original.raw")
            // A plain file where the output directory belongs makes every write fail, as a full disk would.
            val blocked = File(directory, "outputs")
            assertTrue(directory.mkdir())
            try {
                writeRotated(raw)
                blocked.writeText("not a directory")
                val item =
                    OutboxItem(
                        "photo",
                        "owner",
                        "member",
                        "job",
                        OutboxType.PHOTO,
                        OutboxState.PREPARING,
                        1L,
                        takenAtIso = "2026-01-02T09:00:00Z",
                        gallery = true,
                    )
                val failure =
                    runCatching {
                        PhotoProcessor(context).prepare(item, raw, File(blocked, "full.jpg"), File(blocked, "preview.jpg"))
                    }.exceptionOrNull()
                assertTrue(failure is StorageFailure)
                assertTrue(raw.isFile)
            } finally {
                directory.deleteRecursively()
            }
        }

    private fun writeRotated(raw: File) {
        val original = createBitmap(900, 600)
        raw.outputStream().use { assertTrue(original.compress(Bitmap.CompressFormat.JPEG, 85, it)) }
        original.recycle()
        ExifInterface(raw).apply {
            setAttribute(ExifInterface.TAG_DATETIME_ORIGINAL, "2025:12:01 14:30:00")
            setAttribute(ExifInterface.TAG_OFFSET_TIME_ORIGINAL, "+05:30")
            setAttribute(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_ROTATE_90.toString())
            saveAttributes()
        }
    }
}

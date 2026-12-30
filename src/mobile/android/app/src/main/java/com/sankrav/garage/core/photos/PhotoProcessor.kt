package com.sankrav.garage.core.photos

import android.content.Context
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.net.Uri
import androidx.core.graphics.scale
import androidx.exifinterface.media.ExifInterface
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.damage.DamageOval
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.security.MessageDigest
import java.time.Instant
import kotlin.math.roundToInt

/** Shared by intake, gallery import and crash recovery. Recovery never queries a new position. */
internal class PhotoProcessor(
    private val app: Context,
    private val damage: DamageDetector? = null,
    private val confirmed: (String) -> List<DamageOval> = { emptyList() },
) {
    private val lock = Mutex()
    val location = ForegroundLocation(app)
    val images by lazy { privateImageLoader(app) }

    suspend fun stage(
        raw: File,
        source: PhotoInput,
        item: OutboxItem,
        position: Deferred<Coordinates?>? = null,
    ): OutboxItem =
        withContext(Dispatchers.IO) {
            atomicWrite(raw) { stream ->
                when (source) {
                    is PhotoInput.Camera -> source.output.writeTo(stream)
                    is PhotoInput.Gallery -> copyImage(source.uri, stream)
                }
            }
            val at = Instant.parse(item.takenAtIso)
            val evidence = readExif(raw)
            // Reject invalid timestamps while the active camera step can still explain what to correct.
            evidence.freeze(at, item.gallery, null)
            val fix = if (evidence.wantsFix(at, item.gallery)) position?.await() else null
            item.copy(latitude = fix?.latitude, longitude = fix?.longitude, accuracyM = fix?.accuracy)
        }

    private suspend fun copyImage(
        uri: Uri,
        output: FileOutputStream,
    ) {
        if (uri.scheme != "content") throw ApiFailure(400, "Photo.InvalidFile")
        val input = app.contentResolver.openInputStream(uri) ?: throw IOException("Unavailable image")
        input.use {
            val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
            var total = 0L
            while (true) {
                currentCoroutineContext().ensureActive()
                val count = it.read(buffer)
                if (count < 0) break
                total += count
                if (total > MAX_SOURCE_BYTES) throw ApiFailure(400, "Photo.TooLarge")
                output.write(buffer, 0, count)
            }
        }
    }

    suspend fun prepare(
        item: OutboxItem,
        raw: File,
        full: File,
        preview: File,
    ): OutboxItem =
        withContext(Dispatchers.IO) {
            lock.withLock {
                val at = Instant.parse(item.takenAtIso)
                val fix =
                    if (item.latitude != null && item.longitude != null) {
                        Coordinates(item.latitude, item.longitude, item.accuracyM)
                    } else {
                        null
                    }
                val evidence = readExif(raw).freeze(at, item.gallery, fix)
                val encoded = compress(raw, item)
                currentCoroutineContext().ensureActive()
                output(full, encoded.full)
                output(preview, encoded.preview)
                item.copy(
                    sha256Hex = MessageDigest.getInstance("SHA-256").digest(encoded.full).toHexString(),
                    width = encoded.width,
                    height = encoded.height,
                    bytes = encoded.full.size,
                    takenAtIso = evidence.takenAt.toString(),
                    takenAtSource = evidence.timeSource,
                    locationSource = evidence.locationSource,
                    latitude = evidence.coordinates?.latitude,
                    longitude = evidence.coordinates?.longitude,
                    accuracyM = evidence.coordinates?.accuracy,
                )
            }
        }

    private fun readExif(raw: File): PhotoEvidence {
        val exif = ExifInterface(raw)
        val time =
            PhotoEvidence.parseTime(
                exif.getAttribute(ExifInterface.TAG_DATETIME_ORIGINAL),
                exif.getAttribute(ExifInterface.TAG_OFFSET_TIME_ORIGINAL),
                exif.getAttribute(ExifInterface.TAG_SUBSEC_TIME_ORIGINAL),
            )
        val accuracy = exif.getAttributeDouble(ExifInterface.TAG_GPS_H_POSITIONING_ERROR, Double.NaN).takeIf { it.isFinite() }
        val coordinates = exif.latLong?.let { Coordinates(it[0], it[1], accuracy) }
        return PhotoEvidence(time, coordinates)
    }

    private suspend fun compress(
        file: File,
        item: OutboxItem,
    ): Encoded {
        val context = currentCoroutineContext()
        context.ensureActive()
        val bitmap = decodePhoto(file)
        return try {
            damage?.mark(bitmap, item.photoKind, confirmed(item.id))
            var edge = PhotoPipeline.maxEdge
            val full =
                PhotoPipeline.full { step ->
                    context.ensureActive()
                    edge = step.edge
                    encode(bitmap, step)
                }
            val preview =
                PhotoPipeline.thumbnail { step ->
                    context.ensureActive()
                    encode(bitmap, step)
                }
            val size = dimensions(bitmap.width, bitmap.height, edge)
            Encoded(full, preview, size.first, size.second)
        } finally {
            bitmap.recycle()
        }
    }

    private fun encode(
        source: Bitmap,
        step: JpegStep,
    ): ByteArray {
        val (width, height) = dimensions(source.width, source.height, step.edge)
        val bitmap = source.scale(width, height)
        return try {
            val buffer = ByteArrayOutputStream()
            if (!bitmap.compress(Bitmap.CompressFormat.JPEG, step.quality, buffer)) throw ApiFailure(400, "Photo.InvalidFile")
            buffer.toByteArray()
        } finally {
            if (bitmap !== source) bitmap.recycle()
        }
    }

    /**
     * A full disk or failed rename says nothing about the input. Recovery keeps the staged image for another try
     * instead of flagging it unreadable, so only decoding failures surface as IOException.
     */
    private suspend fun output(
        file: File,
        bytes: ByteArray,
    ) {
        try {
            atomicWrite(file) { it.write(bytes) }
        } catch (_: IOException) {
            throw StorageFailure()
        }
    }

    private suspend fun atomicWrite(
        file: File,
        write: suspend (FileOutputStream) -> Unit,
    ) {
        val temp = File(file.path + ".tmp")
        try {
            temp.outputStream().use { stream ->
                write(stream)
                stream.fd.sync()
            }
            currentCoroutineContext().ensureActive()
            if (!temp.renameTo(file)) throw IOException("Photo not finalized")
        } finally {
            temp.delete()
        }
    }

    private class Encoded(
        val full: ByteArray,
        val preview: ByteArray,
        val width: Int,
        val height: Int,
    )

    private companion object {
        const val MAX_SOURCE_BYTES = 128L * 1024 * 1024
    }
}

/** ImageDecoder applies all eight EXIF orientations, including mirrored camera images. */
internal fun decodePhoto(file: File): Bitmap =
    ImageDecoder.decodeBitmap(ImageDecoder.createSource(file)) { decoder, info, _ ->
        decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
        decoder.isMutableRequired = true
        val (w, h) = dimensions(info.size.width, info.size.height, PhotoPipeline.maxEdge)
        decoder.setTargetSize(w, h)
    }

private fun dimensions(
    width: Int,
    height: Int,
    edge: Int,
): Pair<Int, Int> {
    val scale = (edge.toDouble() / maxOf(width, height)).coerceAtMost(1.0)
    return (width * scale).roundToInt().coerceAtLeast(1) to (height * scale).roundToInt().coerceAtLeast(1)
}

internal sealed interface PhotoInput {
    class Camera(
        val output: ByteArrayOutputStream,
    ) : PhotoInput

    class Gallery(
        val uri: Uri,
    ) : PhotoInput
}

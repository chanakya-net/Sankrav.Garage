package com.sankrav.garage

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.unit.IntSize
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.photos.Coordinates
import com.sankrav.garage.core.photos.JpegStep
import com.sankrav.garage.core.photos.PhotoEvidence
import com.sankrav.garage.core.photos.PhotoPipeline
import com.sankrav.garage.core.photos.TimedFix
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.photos.renewalMillis
import com.sankrav.garage.core.photos.selectFix
import com.sankrav.garage.features.photos.Kind
import com.sankrav.garage.features.photos.Prompt
import com.sankrav.garage.features.photos.clampPan
import com.sankrav.garage.features.photos.mapCoordinates
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import java.time.Instant

internal class PhotoPipelineTest {
    private val at = Instant.parse("2026-04-30T07:31:02.123456Z")
    private val fix = Coordinates(12.3456785, -77.1234555, 3.25)
    private val rounded = Coordinates(12.345678, -77.123456, 3.2)

    @Test
    fun oldAndUndatedGalleryPhotosNeverAcquireDeviceLocation() {
        for (time in listOf(null, at.minusSeconds(601), at.plusSeconds(601))) {
            val result = PhotoEvidence(time, null).freeze(at, true, fix)
            assertNull(result.coordinates)
            assertEquals("None", result.locationSource)
        }
        val fresh = PhotoEvidence(at.minusSeconds(600), null).freeze(at, true, fix)
        assertEquals(rounded, fresh.coordinates)
        assertEquals("Device", fresh.locationSource)
        val denied = PhotoEvidence(at, null).freeze(at, true, null)
        assertNull(denied.coordinates)
        assertEquals("None", denied.locationSource)
    }

    @Test
    fun exifWinsAndEvidenceUsesMillisecondAndEvenRounding() {
        val camera = PhotoEvidence(null, null).freeze(at, false, fix)
        assertEquals("Device", camera.timeSource)
        assertEquals(rounded, camera.coordinates)
        assertEquals("2026-04-30T07:31:02.123Z", camera.takenAt.toString())
        val exif = PhotoEvidence.parseTime("2024:02:29 16:43:10", "+05:30", "037911")
        val gallery = PhotoEvidence(exif, fix).freeze(at, true, Coordinates(0.0, 0.0))
        assertEquals("2024-02-29T11:13:10.037Z", gallery.takenAt.toString())
        assertEquals("File", gallery.timeSource)
        assertEquals("File", gallery.locationSource)
        assertEquals(rounded, gallery.coordinates)
        assertNull(PhotoEvidence.parseTime("2023:02:29 16:43:10", "+00:00", null))
        assertNull(PhotoEvidence.parseTime("2024:02:29 16:43:10", null, "01"))
    }

    @Test
    fun rejectsImplausibleEvidenceBeforeUpload() {
        val old = Instant.parse("2019-12-31T23:59:59.999Z")
        assertThrows(ApiFailure::class.java) { PhotoEvidence(old, null).freeze(at, true, fix) }
        assertThrows(ApiFailure::class.java) { PhotoEvidence(null, null).freeze(old, false, null) }
        assertThrows(ApiFailure::class.java) { PhotoEvidence.parseTime("2018:01:01 00:00:00", null, null) }
        val invalid =
            listOf(Coordinates(91.0, 0.0), Coordinates(0.0, -180.1), Coordinates(0.0, Double.NaN))
        invalid.forEach { point -> assertThrows(ApiFailure::class.java) { point.normalized() } }
    }

    @Test
    fun optionalAccuracyNeverInvalidatesUsableCoordinates() {
        for (accuracy in listOf(100_000.1, Double.NaN, Double.POSITIVE_INFINITY, -1.0)) {
            assertEquals(Coordinates(10.0, 20.0), Coordinates(10.0, 20.0, accuracy).normalized())
        }
        assertEquals(100_000.0, Coordinates(10.0, 20.0, 100_000.0).normalized().accuracy)
    }

    @Test
    fun encoderUsesSpecifiedLadderAndStopsAtTarget() {
        val expected = listOf(JpegStep(2560, 82), JpegStep(2560, 72), JpegStep(2560, 62), JpegStep(2048, 72), JpegStep(1600, 72))
        val steps = mutableListOf<JpegStep>()
        PhotoPipeline.full { step ->
            steps.add(step)
            jpeg(1_800_001)
        }
        assertEquals(expected, steps)
        steps.clear()
        PhotoPipeline.full { step ->
            steps.add(step)
            jpeg(1_800_000)
        }
        assertEquals(expected.take(1), steps)
        assertEquals(JpegStep(480, 75), PhotoPipeline.preview)
        assertThrows(ApiFailure::class.java) { PhotoPipeline.full { jpeg(2_097_153) } }
        assertThrows(ApiFailure::class.java) { PhotoPipeline.thumbnail { jpeg(204_801) } }
    }

    @Test
    fun rejectsAppOneAppThirteenAndTruncatedJpegSegments() {
        for (marker in listOf(0xe1, 0xed)) {
            val encoded = jpeg(50)
            encoded[3] = marker.toByte()
            val failure = assertThrows(ApiFailure::class.java) { PhotoPipeline.thumbnail { encoded } }
            assertEquals("Photo.MetadataPresent", failure.code)
        }
        val truncated = jpeg(7)
        assertThrows(ApiFailure::class.java) { PhotoPipeline.thumbnail { truncated } }
    }

    @Test
    fun rejectsLengthlessMarkersBeforeTheScan() {
        for (marker in listOf(0x00, 0x01) + (0xd0..0xd9)) {
            val encoded = byteArrayOf(-1, -40, -1, marker.toByte(), 0, 2, -1, -38, 0, 2)
            val failure = assertThrows(ApiFailure::class.java) { PhotoPipeline.thumbnail { encoded } }
            assertEquals("Photo.InvalidFile", failure.code)
        }
        val filled = byteArrayOf(-1, -40, -1, -1, -32, 0, 2, -1, -38, 0, 2)
        assertEquals(filled.size, PhotoPipeline.thumbnail { filled }.size)
    }

    @Test
    fun storageOnlyAcceptsConfiguredSignedOriginsAndDevelopmentLoopback() {
        val api = "https://garage.invalid/api/"
        val host = "assets.invalid"
        val path = "/container/photo.jpg?sig=test"
        assertEquals("https://$host$path", imageUrl("https://$host$path", host, api))
        for (prefix in listOf(
            "http://$host",
            "https://$host:9000",
            "https://x.$host",
            "https://$host@x.invalid",
            "file://",
            "content://",
        )) {
            assertNull(imageUrl(prefix + path, host, api))
        }
        assertNull(imageUrl("https://$host/photo.jpg", host, api))
        val emulator = "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/devstoreaccount1$path"
        assertNull(imageUrl(emulator, host, api))
        assertNull(imageUrl(emulator, host, "https://garage.sankrav.example/api/"))
        assertNull(imageUrl(emulator, host, "https://garage.sankrav.test.invalid/api/"))
        assertNull(
            imageUrl(
                "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT + 1}/devstoreaccount1$path",
                host,
                "https://garage.sankrav.test/api/",
            ),
        )
        assertNull(
            imageUrl(
                "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/other$path",
                host,
                "https://garage.sankrav.test/api/",
            ),
        )
        assertEquals(emulator.replace("localhost", "10.0.2.2"), imageUrl(emulator, host, "http://10.0.2.2:8080/api/"))
        assertEquals(emulator.replace("localhost", "127.0.0.1"), imageUrl(emulator, host, "https://garage.sankrav.test/api/"))
    }

    @Test
    fun guideOrdersFuelFourSidesInsideAndDamage() {
        val sides = listOf(Prompt.Front, Prompt.Right, Prompt.Back, Prompt.Left)
        assertEquals(listOf(Prompt.FuelGauge) + sides + Prompt.Inside + Prompt.Damage, Prompt.entries)
        assertEquals(Kind.Inside, Prompt.Inside.kind)
        assertEquals(List(4) { Kind.Outside }, sides.map { it.kind })
    }

    @Test
    fun linkRenewalUsesServerTimeAndCannotLoopOnPhoneSkew() {
        val expiry = at.plusSeconds(300)
        assertEquals(270_000L, renewalMillis(expiry, at, at.plusSeconds(900)))
        assertEquals(30_000L, renewalMillis(expiry, null, at.plusSeconds(900)))
        assertEquals(870_000L, renewalMillis(expiry, null, at.minusSeconds(3600)))
        assertEquals(30_000L, renewalMillis(at.minusSeconds(10), at, at))
    }

    @Test
    fun pickerRetainsOnlyFreshPositionsAndPrefersNewerFixes() {
        val warm = TimedFix(fix, 10_000L)
        val newest = TimedFix(rounded, 70_000L)
        assertEquals(warm, selectFix(70_000L, null, warm))
        assertNull(selectFix(70_001L, null, warm))
        assertEquals(newest, selectFix(70_000L, warm, newest))
        assertEquals(newest, selectFix(70_000L, newest, warm))
        assertNull(selectFix(5_000L, warm, null))
    }

    @Test
    fun exifFractionsAcceptOnlyTrimmedAsciiDigits() {
        fun parse(raw: String) = PhotoEvidence.parseTime("2025:12:01 09:00:00", "+00:00", raw)
        val base = Instant.parse("2025-12-01T09:00:00Z")
        assertEquals(base.plusMillis(250), parse(" 25 "))
        assertEquals(base.plusMillis(123), parse("123456"))
        for (value in listOf("-2", "+1", "1.2", "123a", "३")) assertEquals(base, parse(value))
    }

    @Test
    fun panningIgnoresOvershootAndAllowsImmediateReverse() {
        val bounds = IntSize(100, 200)
        val edge = clampPan(Offset(-900f, 500f), 2f, bounds)
        assertEquals(Offset(-50f, 100f), edge)
        assertEquals(Offset(-49f, 99f), clampPan(edge + Offset(1f, -1f), 2f, bounds))
        assertEquals(Offset.Zero, clampPan(edge, 1f, bounds))
    }

    @Test
    fun mapUriCoordinatesArePlainDecimals() {
        assertEquals("0.000001,-0.000034", mapCoordinates(0.000001, -0.000034))
    }

    @Test
    fun previewReducesQualityOnlyWhenNeeded() {
        val tried = mutableListOf<JpegStep>()
        val result =
            PhotoPipeline.thumbnail { step ->
                tried.add(step)
                jpeg(if (step.quality > 65) 204_801 else 204_800)
            }
        assertEquals(204_800, result.size)
        assertEquals(listOf(JpegStep(480, 75), JpegStep(480, 65)), tried)
    }

    private fun jpeg(size: Int) = byteArrayOf(-1, -40, -1, -32, 0, 2, -1, -38, 0, 2).copyOf(size)
}

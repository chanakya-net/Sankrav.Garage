package com.sankrav.garage.core.photos

import com.sankrav.garage.core.api.ApiFailure
import java.math.RoundingMode
import java.time.DateTimeException
import java.time.Duration
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.ResolverStyle
import java.time.temporal.ChronoUnit
import java.util.Locale

internal data class Coordinates(
    val latitude: Double,
    val longitude: Double,
    val accuracy: Double? = null,
) {
    fun normalized(): Coordinates {
        if (latitude !in -90.0..90.0 || longitude !in -180.0..180.0) {
            throw ApiFailure(400, "Photo.InvalidEvidence")
        }
        return Coordinates(latitude.rounded(6), longitude.rounded(6), accuracy?.takeIf { it in 0.0..100_000.0 }?.rounded(1))
    }

    private fun Double.rounded(scale: Int) = toBigDecimal().setScale(scale, RoundingMode.HALF_EVEN).toDouble()
}

internal data class Evidence(
    val takenAt: Instant,
    val timeSource: String,
    val coordinates: Coordinates?,
    val locationSource: String,
)

internal class PhotoEvidence(
    private val fileTime: Instant?,
    private val gps: Coordinates?,
) {
    fun wantsFix(
        at: Instant,
        gallery: Boolean,
    ): Boolean = gps == null && (!gallery || (fileTime != null && Duration.between(fileTime, at).abs() <= RECENT))

    fun freeze(
        at: Instant,
        gallery: Boolean,
        fix: Coordinates?,
    ): Evidence {
        val time = (fileTime ?: at).truncatedTo(ChronoUnit.MILLIS)
        if (time < EARLIEST) throw ApiFailure(400, "Photo.InvalidEvidence")
        val coordinates = gps ?: fix?.takeIf { wantsFix(at, gallery) }
        val source =
            when {
                gps != null -> "File"
                coordinates != null -> "Device"
                else -> "None"
            }
        return Evidence(time, if (fileTime != null) "File" else "Device", coordinates?.normalized(), source)
    }

    companion object {
        private val EARLIEST = Instant.parse("2020-01-01T00:00:00Z")
        private val RECENT = Duration.ofMinutes(10)
        private val DATE = DateTimeFormatter.ofPattern("uuuu:MM:dd HH:mm:ss", Locale.ROOT).withResolverStyle(ResolverStyle.STRICT)

        /** An offset-free wall clock cannot prove a gallery image was taken here and now. */
        fun parseTime(
            date: String?,
            offset: String?,
            fraction: String?,
        ): Instant? {
            if (date.isNullOrBlank()) return null
            return try {
                val milliseconds =
                    fraction
                        .orEmpty()
                        .trim()
                        .takeIf { digits -> digits.all { it in '0'..'9' } }
                        .orEmpty()
                        .take(3)
                        .padEnd(3, '0')
                        .toLongOrNull() ?: 0L
                val local = LocalDateTime.parse(date.trim(), DATE)
                if (local.toInstant(ZoneOffset.MIN) < EARLIEST) throw ApiFailure(400, "Photo.InvalidEvidence")
                if (offset.isNullOrBlank()) return null
                local.toInstant(ZoneOffset.of(offset.trim())).plusMillis(milliseconds)
            } catch (_: DateTimeException) {
                null
            }
        }
    }
}

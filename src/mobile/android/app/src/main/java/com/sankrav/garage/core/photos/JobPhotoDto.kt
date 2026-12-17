package com.sankrav.garage.core.photos

import com.sankrav.garage.core.api.InstantSerializer
import kotlinx.serialization.Serializable
import java.time.Instant

/** Used for both upload acknowledgement and the ordered, short-lived gallery projection. */
@Serializable
internal data class JobPhotoDto(
    val id: String,
    val jobId: String,
    val kind: String,
    val width: Int,
    val height: Int,
    val bytes: Int,
    @Serializable(with = InstantSerializer::class)
    val takenAt: Instant,
    val takenAtSource: String,
    val latitude: Double? = null,
    val longitude: Double? = null,
    val locationAccuracyM: Double? = null,
    val locationSource: String,
    @Serializable(with = InstantSerializer::class)
    val uploadedAt: Instant,
    val phoneClockLooksWrong: Boolean,
    val memberId: String,
    val takenByName: String,
    val viewUrl: String,
    val previewUrl: String,
    @Serializable(with = InstantSerializer::class)
    val linksExpireAt: Instant,
) {
    override fun toString() = "JobPhotoDto(redacted)"
}

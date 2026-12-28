package com.sankrav.garage.features.photos

import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.photos.JobPhotoDto

/** Local drafts and uploaded evidence share presentation, never their storage or delete operations. */
internal sealed class GalleryPhoto(
    val id: String,
    val kind: Kind,
    val source: String?,
    val latitude: Double?,
    val longitude: Double?,
) {
    class Draft(
        val item: OutboxItem,
    ) : GalleryPhoto(item.id, Kind.valueOf(requireNotNull(item.photoKind)), item.locationSource, item.latitude, item.longitude)

    class Saved(
        val photo: JobPhotoDto,
    ) : GalleryPhoto(
            photo.id,
            intakeKinds.firstOrNull { it.name == photo.kind } ?: Kind.Other,
            photo.locationSource,
            photo.latitude,
            photo.longitude,
        )
}

internal class GalleryContent(
    val ready: List<GalleryPhoto>,
    val pending: List<OutboxItem>,
    val zone: String,
    pendingKinds: List<String> = emptyList(),
) {
    val kinds = ready.map { it.kind.name }

    val guideKinds = kinds + pendingKinds

    fun group(kind: Kind?) = ready.filter { it.kind == kind }

    companion object {
        fun intake(
            local: List<OutboxItem>,
            zone: String,
        ): GalleryContent {
            val (ready, pending) =
                local.partition { item ->
                    item.state == OutboxState.WAITING && item.sha256Hex != null && intakeKinds.any { it.name == item.photoKind }
                }
            return GalleryContent(ready.map(GalleryPhoto::Draft), pending, zone)
        }

        fun job(
            saved: List<JobPhotoDto>,
            local: List<OutboxItem>,
            zone: String,
        ): GalleryContent {
            // Failed uploads must stay actionable, even when the server has a copy.
            val ids = saved.map { it.id }.toSet()
            val pending = local.filter { it.id !in ids || it.state == OutboxState.FAILED }
            val queued = pending.filter { it.state != OutboxState.BLOCKED && it.id !in ids }.mapNotNull { it.photoKind }
            return GalleryContent(saved.map(GalleryPhoto::Saved), pending, zone, queued)
        }
    }
}

package com.sankrav.garage.core.outbox

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.Deadline
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_CREATED
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobNoteDto
import com.sankrav.garage.core.api.PhotoBody
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.photos.JobPhotoDto
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.time.Instant

/** Re-read job visibility before a send, including after a new login. Closed jobs still accept notes. */
internal class OutboxSender(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val files: OutboxFiles,
) {
    suspend fun verify(
        workspace: Workspace,
        item: OutboxItem,
    ): JobDetailDto = session.read(workspace.epoch) { job(workspace, item, it) }

    private suspend fun job(
        workspace: Workspace,
        item: OutboxItem,
        token: String,
    ): JobDetailDto {
        if (!item.belongsTo(workspace.scope)) throw StaleScope()
        val job = api.get<JobDetailDto>("jobs/${item.jobId}", token)
        if (job.id != item.jobId) throw ProtocolFailure()
        if (workspace.role == WorkshopRole.Mechanic && job.assignee?.memberId != item.memberId) {
            throw ApiFailure(403, "Job.NotFound")
        }
        return job
    }

    suspend fun send(
        workspace: Workspace,
        item: OutboxItem,
        stillClaimed: suspend () -> Boolean,
    ): Boolean =
        session.sendEvidence(workspace.epoch) { token ->
            val job = job(workspace, item, token)
            if (!stillClaimed()) return@sendEvidence false
            when (item.itemType) {
                OutboxType.NOTE -> {
                    if (!recorded(job, item)) sendNote(workspace, item, token)
                }

                OutboxType.PHOTO -> {
                    if (job.workStatus.workLocked) {
                        verifyReplay(item, token)
                        if (!stillClaimed()) return@sendEvidence false
                    }
                    sendPhoto(item, token)
                }
            }
            true
        }

    private suspend fun sendNote(
        workspace: Workspace,
        item: OutboxItem,
        token: String,
    ) {
        val body =
            buildJsonObject {
                put("noteId", item.id)
                put("body", requireNotNull(item.noteBody))
            }
        try {
            val sent = api.send<JobNoteDto>(Verb.Post, "jobs/${item.jobId}/notes", token, body)
            if (sent.status != HTTP_CREATED || !sent.value.matches(item)) throw ProtocolFailure()
        } catch (failure: ApiFailure) {
            if (failure.code != "Job.NoteIdTaken" || !recorded(job(workspace, item, token), item)) throw failure
        }
    }

    private fun recorded(
        job: JobDetailDto,
        item: OutboxItem,
    ): Boolean {
        val note = job.notes.firstOrNull { it.id == item.id } ?: return false
        if (!note.matches(item)) throw ApiFailure(409, "Job.NoteIdTaken")
        return true
    }

    private fun JobNoteDto.matches(item: OutboxItem) = id == item.id && memberId == item.memberId && body == item.noteBody

    /** Never upload a new image to a work-locked job. An existing ID still requires server digest verification. */
    private suspend fun verifyReplay(
        item: OutboxItem,
        token: String,
    ) {
        val photos = api.get<List<JobPhotoDto>>("jobs/${item.jobId}/photos", token)
        val saved = photos.singleOrNull { it.id == item.id } ?: throw ApiFailure(409, "Job.Closed")
        if (!saved.matches(item)) throw ApiFailure(409, "Photo.IdTaken")
    }

    private suspend fun sendPhoto(
        item: OutboxItem,
        token: String,
    ) {
        if (!files.ready(item)) throw ApiFailure(400, "Photo.FileMissing")
        val path = "jobs/${item.jobId}/photos/${item.id}"
        val body = PhotoBody(files.full(item), files.preview(item), item.fields())
        // Only PUT proves the digest. The list lacks SHA-256, so a conflicting ID must stay for explicit
        // review even when its dimensions and timestamps match. A matching replay is returned as HTTP 200.
        val response = api.exchange(ApiCall(Verb.Put, path, token, body, deadline = Deadline.Upload))
        if (response.status != HTTP_CREATED && response.status != HTTP_OK) throw ProtocolFailure()
        if (!api.decode<JobPhotoDto>(response.body).matches(item)) throw ProtocolFailure()
    }

    private fun JobPhotoDto.matches(item: OutboxItem): Boolean =
        id == item.id && jobId == item.jobId && memberId == item.memberId &&
            width == item.width && height == item.height && bytes == item.bytes &&
            kind == item.photoKind && takenAt == Instant.parse(item.takenAtIso) && takenAtSource == item.takenAtSource &&
            locationSource == item.locationSource && latitude.sameValue(item.latitude) && longitude.sameValue(item.longitude) &&
            locationAccuracyM.sameValue(item.accuracyM)

    // Primitive comparison treats signed zeros as equal, matching Room and the API's decimal normalization.
    private fun Double?.sameValue(other: Double?): Boolean =
        when {
            this == null -> other == null
            other == null -> false
            else -> this - other == 0.0
        }

    private fun OutboxItem.fields() =
        buildMap {
            put("sha256", requireNotNull(sha256Hex))
            put("kind", requireNotNull(photoKind))
            put("takenAt", requireNotNull(takenAtIso))
            put("takenAtSource", requireNotNull(takenAtSource))
            put("locationSource", requireNotNull(locationSource))
            if (locationSource != "None") {
                put("latitude", requireNotNull(latitude).toBigDecimal().toPlainString())
                put("longitude", requireNotNull(longitude).toBigDecimal().toPlainString())
                accuracyM?.let { put("locationAccuracyM", it.toBigDecimal().toPlainString()) }
            }
        }
}

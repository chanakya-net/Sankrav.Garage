package com.sankrav.garage.core.photos

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import java.time.Duration
import java.time.Instant

internal class PhotoRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) {
    suspend fun list(
        workspace: Workspace,
        jobId: String,
    ): List<JobPhotoDto> = page(workspace, jobId).photos

    suspend fun page(
        workspace: Workspace,
        jobId: String,
    ): PhotoPage =
        session.read(workspace.epoch) { token ->
            val response = api.exchange(ApiCall(Verb.Get, "jobs/$jobId/photos", token))
            if (response.status != HTTP_OK) throw ProtocolFailure()
            val photos = api.decode<List<JobPhotoDto>>(response.body)
            if (photos.any { it.jobId != jobId || !it.id.matches(VALID_ID) }) throw ProtocolFailure()
            PhotoPage(photos, response.date)
        }

    suspend fun remove(
        workspace: Workspace,
        jobId: String,
        id: String,
    ) {
        if (!id.matches(VALID_ID)) throw ProtocolFailure()
        session.write(workspace.epoch) { token -> api.sendNoContent(Verb.Delete, "jobs/$jobId/photos/$id", token, null) }
    }

    private companion object {
        val VALID_ID = Regex("[0-9a-fA-F-]{36}")
    }
}

internal class PhotoPage(
    val photos: List<JobPhotoDto>,
    val date: Instant?,
)

/** The API issues 1–15 minute links. Prefer its clock and bound retries when a proxy strips Date. */
internal fun renewalMillis(
    expires: Instant,
    date: Instant?,
    localNow: Instant,
): Long {
    val lifetime = Duration.between(date ?: localNow, expires).seconds
    return (lifetime - 30L).coerceIn(30L, 870L) * 1000L
}

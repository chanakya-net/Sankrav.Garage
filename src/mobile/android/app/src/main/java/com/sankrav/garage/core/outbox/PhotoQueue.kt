package com.sankrav.garage.core.outbox

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.stored
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.UUID

internal typealias Preparer = suspend (OutboxItem, File, File, File) -> OutboxItem

internal class PhotoQueue(
    private val store: OutboxStore,
    private val files: OutboxFiles,
    private val process: Preparer,
) {
    private val lock = Mutex()
    private val writers = mutableMapOf<String, Long>()

    /** One sweep, before session restoration. Incomplete raw copies never become recovery inputs. */
    suspend fun recover() =
        stored {
            // Process-wide startup runs once, before any worker can claim. No prior lease can still be live.
            store.dao.reclaim(Long.MAX_VALUE)
            clearDrafts()
            val photos = store.dao.photos()
            files.sweep(photos)
            for (row in photos) {
                if (missing(row)) {
                    store.dao.update(row.failed("Photo.FileMissing"))
                    files.remove(row)
                }
            }
        }

    /** A blocked row keeps its staged input or final files for manual retry, so it needs them too. */
    private fun missing(item: OutboxItem) =
        when (item.state) {
            OutboxState.PREPARING -> !files.raw(item).isFile
            OutboxState.UPLOADING, OutboxState.WAITING -> !files.ready(item)
            OutboxState.BLOCKED -> if (item.sha256Hex == null) !files.raw(item).isFile else !files.ready(item)
            OutboxState.FAILED -> false
        }

    suspend fun reserve(
        workspace: Workspace,
        jobId: String,
        kind: String,
        gallery: Boolean,
        takenAt: Instant,
    ): OutboxItem =
        lock.withLock {
            val id = UUID.randomUUID().toString()
            val prefix = workspace.scope.bucket() + "/" + id
            val item =
                OutboxItem(
                    id = id,
                    ownerKey = workspace.scope.ownerKey,
                    memberId = workspace.memberId,
                    jobId = jobId,
                    itemType = OutboxType.PHOTO,
                    state = OutboxState.PREPARING,
                    createdAtEpochMs = System.currentTimeMillis(),
                    photoKind = kind,
                    takenAtIso = Instant.ofEpochMilli(takenAt.toEpochMilli()).toString(),
                    gallery = gallery,
                    photoFilePath = "$prefix.jpg",
                    previewFilePath = "${prefix}_preview.jpg",
                )
            files.createDirectory(item)
            store.insert(workspace, item)
            writers[id] = workspace.epoch
            item
        }

    /** A process restart or a switch back to this membership may find a finalized raw image. */
    suspend fun resume(workspace: Workspace) {
        val pending =
            lock.withLock {
                stored { store.dao.photos() }.filter {
                    it.belongsTo(workspace.scope) && it.state == OutboxState.PREPARING && writers[it.id] != workspace.epoch
                }
            }
        for (item in pending) {
            try {
                prepare(workspace, item, recovering = true)
            } catch (_: ApiFailure) {
                // Invalid input is flagged for recapture. Continue recovering independent reservations.
            }
        }
    }

    /**
     * A recovered input is durable. Invalid recovered input is flagged for recapture, never silently deleted.
     * Only invalid input or abandoning an explicit live capture discards the reservation.
     */
    suspend fun prepare(
        workspace: Workspace,
        item: OutboxItem,
        recovering: Boolean = false,
    ): Boolean =
        lock.withLock {
            val row = store.owned(workspace, item.id) ?: return false
            if (row.state != OutboxState.PREPARING) return false
            writers.remove(item.id)
            // Freeze the fix before decoding. Recovery must never sample today's location for an earlier photo.
            val staged = row.copy(latitude = item.latitude, longitude = item.longitude, accuracyM = item.accuracyM)
            var committed = false
            var abandon = !recovering
            try {
                if (!store.replace(workspace, row, staged)) return false
                val ready = encode(staged)
                currentCoroutineContext().ensureActive()
                // Observe the commit result even if cancellation races Room's return to the caller.
                withContext(NonCancellable) {
                    committed = store.replace(workspace, staged, ready)
                    if (committed) files.raw(row).delete()
                }
                committed
            } catch (invalid: ApiFailure) {
                if (recovering) withContext(NonCancellable) { flag(workspace, staged, invalid) } else abandon = true
                throw invalid
            } finally {
                if (!committed) {
                    withContext(NonCancellable) {
                        files.removeOutputs(row)
                        if (abandon) abandonLocked(row)
                    }
                }
            }
        }

    private suspend fun flag(
        workspace: Workspace,
        staged: OutboxItem,
        invalid: ApiFailure,
    ) {
        if (store.replace(workspace, staged, staged.failed(invalid.code ?: "Photo.InvalidFile"))) files.remove(staged)
    }

    private suspend fun encode(row: OutboxItem): OutboxItem {
        val raw = files.raw(row)
        if (!raw.isFile) throw ApiFailure(400, "Photo.FileMissing")
        return try {
            val result = process(row, raw, files.full(row), files.preview(row))
            if (!files.ready(result)) throw ApiFailure(400, "Photo.FileMissing")
            result.copy(state = OutboxState.WAITING)
        } catch (_: IOException) {
            // Only decoding and reading the input raise IOException. Output write failures arrive as StorageFailure.
            throw ApiFailure(400, "Photo.InvalidFile")
        } catch (_: IllegalArgumentException) {
            throw ApiFailure(400, "Photo.InvalidFile")
        }
    }

    /** A cancelled capture owns its reservation even after logout, never a committed upload. */
    suspend fun abandon(item: OutboxItem) = lock.withLock { abandonLocked(item) }

    private suspend fun abandonLocked(item: OutboxItem) {
        writers.remove(item.id)
        val removed = stored { store.dao.abandon(item.id, item.ownerKey, item.memberId) }
        if (removed == 1 || stored { store.dao.find(item.id) } == null) files.remove(item)
    }

    suspend fun clearDrafts() =
        lock.withLock {
            stored {
                for (row in store.dao.orphanDrafts()) {
                    store.dao.delete(row)
                    files.remove(row)
                }
            }
        }

    /** Temporary captures are not durable evidence. Keep only completed, atomically staged input for recovery. */
    suspend fun clearTemporary(userId: String) =
        lock.withLock {
            val rows = stored { store.dao.photos() }
            for (row in rows) {
                if (userId == "*" || row.ownerKey.startsWith("$userId:")) clearTemporary(row)
            }
        }

    private suspend fun clearTemporary(row: OutboxItem) {
        if (row.state == OutboxState.PREPARING && !files.raw(row).isFile) {
            abandonLocked(row)
        }
        writers.remove(row.id)
        val targets = listOf(files.raw(row), files.full(row), files.preview(row))
        for (target in targets) {
            val temp = File(target.path + ".tmp")
            if (!temp.delete() && temp.exists()) throw StorageFailure()
        }
    }

    private fun OutboxItem.failed(code: String) =
        copy(
            state = OutboxState.FAILED,
            errorCode = code,
            claimId = null,
            leaseUntilEpochMs = null,
            // The files are gone. Without a digest the gallery never offers a deleted preview to the image loader.
            sha256Hex = null,
        )
}

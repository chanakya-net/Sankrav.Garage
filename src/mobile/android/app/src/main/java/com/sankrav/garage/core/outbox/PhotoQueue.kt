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

/** An optional second look at a photo that is ready to send. It may find something a person has to answer first. */
internal interface PhotoReview {
    /** How long a photo waits for an answer. */
    val answerMs: Long

    fun wants(item: OutboxItem): Boolean

    /** Null if there is nothing to ask about the photo in [raw]. Otherwise calling the result shows the question. */
    suspend fun look(
        item: OutboxItem,
        raw: File,
    ): (() -> Unit)?

    /** Called when a photo no longer needs its question or answer. */
    fun forget(id: String)

    /** Called when an answer could not be stored, so that it can be given again. */
    fun reopen(id: String)
}

internal class PhotoQueue(
    private val store: OutboxStore,
    private val files: OutboxFiles,
    private val review: PhotoReview? = null,
    private val process: Preparer,
) {
    private val lock = Mutex()

    /**
     * Photos kept back for a second look, as they were before encoding. An entry lasts until the answer, the end of the
     * wait or the end of the session, and is never PREPARING. After a restart the photos go out as they are.
     */
    private val held = mutableMapOf<String, OutboxItem>()
    private val writers = mutableMapOf<String, Long>()

    /** One sweep, before session restoration. Incomplete raw copies never become recovery inputs. */
    suspend fun recover() =
        stored {
            // Process-wide startup runs once, before any worker can claim. No prior lease can still be live.
            store.dao.reclaim(Long.MAX_VALUE)
            store.dao.endWaits()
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
     * Only invalid input or abandoning an explicit live capture discards the reservation. A photo kept back for a
     * second look is handed to [onHold] with the commit, so that a cancelled capture can't leave it without one.
     */
    suspend fun prepare(
        workspace: Workspace,
        item: OutboxItem,
        recovering: Boolean = false,
        onHold: () -> Unit = {},
    ): Boolean =
        lock.withLock {
            val row = store.owned(workspace, item.id) ?: return false
            if (row.state != OutboxState.PREPARING) return false
            if (recovering) writers.remove(item.id)
            // Freeze the fix before decoding. Recovery must never sample today's location for an earlier photo.
            val staged = row.copy(latitude = item.latitude, longitude = item.longitude, accuracyM = item.accuracyM)
            var committed = false
            var abandon = !recovering
            try {
                if (!store.replace(workspace, row, staged)) return false
                val encoded = encode(staged)
                val holding = !recovering && review?.wants(encoded) == true
                currentCoroutineContext().ensureActive()
                // Observe the commit result even if cancellation races Room's return to the caller.
                withContext(NonCancellable) { committed = publish(workspace, staged, encoded, onHold.takeIf { holding }) }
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

    /** From here on the photo is no longer its capture's to delete. It is kept back first if there is an [onHold]. */
    private suspend fun publish(
        workspace: Workspace,
        staged: OutboxItem,
        encoded: OutboxItem,
        onHold: (() -> Unit)?,
    ): Boolean {
        val until = if (onHold == null) null else System.currentTimeMillis() + LOOK_MS
        if (!store.replace(workspace, staged, encoded.copy(nextRetryAtEpochMs = until))) return false
        writers.remove(staged.id)
        if (onHold == null) {
            files.raw(staged).delete()
            review?.forget(staged.id)
        } else {
            held[staged.id] = staged
            onHold()
        }
        return true
    }

    suspend fun held(id: String): OutboxItem? = lock.withLock { held[id] }

    /**
     * Keeps the photo back a little longer for an answer and shows the question. One that has joined a saved job
     * meanwhile goes out at once. Both happen under the lock, so no question can appear after its photo is settled.
     */
    suspend fun ask(
        workspace: Workspace,
        id: String,
        show: () -> Unit,
    ): Boolean =
        lock.withLock {
            val staged = held[id] ?: return false
            val row = store.owned(workspace, id) ?: return false
            if (review == null || !row.awaitsAnswer() || row.jobId != staged.jobId) return false
            val asked = store.replace(workspace, row, row.copy(nextRetryAtEpochMs = System.currentTimeMillis() + review.answerMs))
            if (asked) show()
            asked
        }

    /**
     * Returns the photo to its staged input to draw it again. The caller must prepare it. That is refused once a send
     * may have started, because the server could already hold the first version under this ID.
     */
    suspend fun redraw(
        workspace: Workspace,
        id: String,
    ): OutboxItem? =
        lock.withLock {
            val staged = held[id] ?: return null
            try {
                val row = store.owned(workspace, id)
                if (row == null || !row.awaitsAnswer() || !files.raw(row).isFile) return null
                val next = staged.copy(jobId = row.jobId)
                if (!store.replace(workspace, row, next)) return null
                held.remove(id)
                next
            } catch (failure: StorageFailure) {
                review?.reopen(id)
                throw failure
            }
        }

    /** Ends the wait. The photo goes out as it is, whether or not its session is still open. */
    suspend fun settle(id: String) = lock.withLock { held[id]?.let { settleLocked(it) } }

    /** Nobody can answer once the session has ended. */
    suspend fun settleAll() = lock.withLock { held.values.toList().forEach { settleLocked(it) } }

    private suspend fun settleLocked(item: OutboxItem) =
        withContext(NonCancellable) {
            held.remove(item.id)
            review?.forget(item.id)
            files.raw(item).delete()
            stored { store.dao.endWait(item.id) }
        }

    /** Removes a photo that its row no longer needs. */
    suspend fun remove(item: OutboxItem) = lock.withLock { drop(item) }

    private fun drop(item: OutboxItem) {
        held.remove(item.id)
        review?.forget(item.id)
        files.remove(item)
    }

    private suspend fun flag(
        workspace: Workspace,
        staged: OutboxItem,
        invalid: ApiFailure,
    ) {
        if (store.replace(workspace, staged, staged.failed(invalid.code ?: "Photo.InvalidFile"))) drop(staged)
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

    /**
     * A cancelled capture owns its reservation even after logout, but only until its photo is ready. After that the
     * photo may be back at PREPARING to be drawn again, and is no longer the capture's to delete.
     */
    suspend fun abandon(item: OutboxItem) =
        lock.withLock {
            if (item.id !in writers) return@withLock
            try {
                abandonLocked(item)
            } finally {
                writers.remove(item.id)
            }
        }

    /** The capture stays the owner if this fails, so that it can try once more. */
    private suspend fun abandonLocked(item: OutboxItem) {
        val removed = stored { store.dao.abandon(item.id, item.ownerKey, item.memberId) }
        if (removed == 1 || stored { store.dao.find(item.id) } == null) drop(item)
        writers.remove(item.id)
    }

    suspend fun clearDrafts() =
        lock.withLock {
            stored {
                for (row in store.dao.orphanDrafts()) {
                    store.dao.delete(row)
                    drop(row)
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

    private companion object {
        const val LOOK_MS = 60_000L
    }
}

/** Kept back and never claimed for sending. A claim clears the time for good, so this can't become true again after one. */
internal fun OutboxItem.awaitsAnswer(now: Long = System.currentTimeMillis()) =
    state == OutboxState.WAITING && attemptCount == 0 && serverRetryAtEpochMs == null && (nextRetryAtEpochMs ?: 0) > now

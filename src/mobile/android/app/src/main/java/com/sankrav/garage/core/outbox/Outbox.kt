package com.sankrav.garage.core.outbox

import android.content.Context
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.db.RoomTransactor
import com.sankrav.garage.core.db.stored
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.time.Instant
import java.util.UUID

/** Process-wide owner of evidence. No dependency on an activity or an online work-command journal. */
internal class Outbox(
    app: Context,
    database: GarageDatabase,
    private val session: SessionCoordinator,
    api: GarageApi,
    private val scope: CoroutineScope,
    dao: OutboxDao = database.outbox(),
) : SessionParticipant {
    lateinit var preparer: Preparer
    var review: PhotoReview? = null
    private val current: Workspace?
        get() = (session.state.value as? SessionState.Active)?.workspace

    private val store = OutboxStore(dao, RoomTransactor(database)) { current }
    private val files by lazy { OutboxFiles(File(app.filesDir, "outbox")) }
    private val photos by lazy { PhotoQueue(store, files, review, preparer) }
    private val sender by lazy { OutboxSender(api, session, files) }
    private val scheduler = OutboxScheduler(app, store)
    private val notifications = MutableSharedFlow<OutboxEvent>(extraBufferCapacity = 16)
    private val drain by lazy { OutboxDrain(app, store, sender, files, notifications) }
    val events = notifications.asSharedFlow()

    private val manualRetry = Mutex()
    private val looking = Mutex()
    private val startup = Mutex()
    private var started = false

    @Volatile private var recovered = false

    /** Recovery is exclusive to cold start. Service startup retries must not sweep a live writer or claim. */
    suspend fun start() =
        startup.withLock {
            if (started) return@withLock
            started = true
            try {
                photos.recover()
            } finally {
                recovered = true
                observeSession()
            }
        }

    private fun observeSession() {
        scope.launch {
            session.state.collectLatest { state ->
                if (state is SessionState.Active) activate(state.workspace)
            }
        }
    }

    private suspend fun activate(workspace: Workspace) {
        try {
            schedule(workspace)
            photos.resume(workspace)
            schedule(workspace)
        } catch (_: StaleScope) {
            // A newer workspace owns the next activation.
        } catch (_: StorageFailure) {
            // The durable queue remains available on the next foreground or startup.
        }
    }

    /**
     * On foreground. Connected WorkManager constraints handle network restoration without a live activity. Staged
     * input left PREPARING by a storage failure is encoded again here instead of waiting for the next process start.
     */
    suspend fun wake() =
        withContext(Dispatchers.IO) {
            val workspace = current ?: return@withContext
            if (recovered) activate(workspace) else schedule(workspace)
        }

    private suspend fun schedule(workspace: Workspace) {
        try {
            stored { scheduler.schedule(workspace) }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            // A platform or storage failure scheduling the wake-up does not undo a committed item.
            // Re-enqueueing the note from the UI would duplicate it. Foreground and startup retry scheduling.
        }
    }

    suspend fun deferRestore(
        bucket: String,
        deadline: Instant,
    ): Boolean = stored { scheduler.deferRestore(bucket, deadline) }

    suspend fun runWorker(
        workspace: Workspace,
        alarm: Boolean,
    ) {
        if (!alarm) drain.drain(workspace)
        stored { scheduler.schedule(workspace, alarm) }
    }

    fun observe(workspace: Workspace): Flow<List<OutboxItem>> =
        combine(store.dao.observe(workspace.scope.ownerKey, workspace.memberId), session.state) { rows, state ->
            if ((state as? SessionState.Active)?.workspace == workspace) rows else emptyList()
        }

    suspend fun addNote(
        workspace: Workspace,
        jobId: String,
        body: String,
    ) = withContext(Dispatchers.IO) {
        val note = body.trim()
        if (note.length !in 1..MAX_NOTE_LENGTH) throw ApiFailure(400, "Job.InvalidNote")
        val row =
            OutboxItem(
                id = UUID.randomUUID().toString(),
                ownerKey = workspace.scope.ownerKey,
                memberId = workspace.memberId,
                jobId = jobId,
                itemType = OutboxType.NOTE,
                state = OutboxState.WAITING,
                createdAtEpochMs = System.currentTimeMillis(),
                noteBody = note,
            )
        store.insert(workspace, row)
        schedule(workspace)
    }

    fun raw(item: OutboxItem) = files.raw(item)

    fun full(item: OutboxItem) = files.full(item)

    fun preview(item: OutboxItem) = files.preview(item)

    suspend fun reserve(
        workspace: Workspace,
        jobId: String,
        kind: String,
        gallery: Boolean,
        takenAt: Instant,
    ): OutboxItem = withContext(Dispatchers.IO) { photos.reserve(workspace, jobId, kind, gallery, takenAt) }

    suspend fun prepare(
        workspace: Workspace,
        item: OutboxItem,
    ): Boolean =
        withContext(Dispatchers.IO) {
            val ready = photos.prepare(workspace, item) { look(workspace, item.id) }
            if (ready) schedule(workspace)
            ready
        }

    /** Runs beside the camera, so the next picture never waits for it. The queue sends the photo even if this fails. */
    private fun look(
        workspace: Workspace,
        id: String,
    ) {
        val second = review ?: return
        scope.launch(Dispatchers.IO) {
            try {
                // Each look opens a full picture. Many at once, as after a large selection, would not fit in memory.
                val asked =
                    looking.withLock {
                        val item = photos.held(id) ?: return@launch
                        val show = second.look(item, files.raw(item))
                        show != null && photos.ask(workspace, id, show)
                    }
                if (asked) delay(second.answerMs)
            } catch (_: StaleScope) {
                // The session has ended, and with it the wait.
            } catch (_: StorageFailure) {
                // Without a stored wait there is nothing to answer.
            }
            settle(workspace, id)
        }
    }

    private suspend fun settle(
        workspace: Workspace,
        id: String,
    ) {
        try {
            photos.settle(id)
        } catch (_: StorageFailure) {
            // The stored time ends the wait instead.
        }
        schedule(workspace)
    }

    /**
     * Sends a photo that was kept back, drawn again first when a person confirmed something in it. An answer outlives
     * the job pane that it was given in.
     */
    fun answer(
        workspace: Workspace,
        id: String,
        redraw: Boolean,
    ) {
        scope.launch(Dispatchers.IO) {
            try {
                val staged = if (redraw) photos.redraw(workspace, id) else null
                if (staged != null) {
                    recover(workspace, staged)
                } else {
                    review?.forget(id)
                    settle(workspace, id)
                }
            } catch (_: StaleScope) {
                // The session has ended, and with it the wait.
            } catch (_: StorageFailure) {
                // The question is open again until the wait ends.
            }
        }
    }

    suspend fun abandon(item: OutboxItem) = withContext(Dispatchers.IO) { photos.abandon(item) }

    suspend fun retry(
        workspace: Workspace,
        id: String,
    ) = withContext(Dispatchers.IO) {
        manualRetry.withLock {
            val row = store.owned(workspace, id) ?: return@withLock
            if (!row.eligibleForRetry(System.currentTimeMillis())) return@withLock
            if (row.state == OutboxState.BLOCKED) reauthorize(workspace, row)
            val staged = row.itemType == OutboxType.PHOTO && row.sha256Hex == null
            val state = if (staged) OutboxState.PREPARING else OutboxState.WAITING
            val next = row.copy(state = state, errorCode = null, nextRetryAtEpochMs = null, serverRetryAtEpochMs = null)
            // Room can commit PREPARING just as the caller is cancelled. The encoder must start all the same.
            withContext(NonCancellable) {
                if (!store.replace(workspace, row, next)) return@withContext
                if (staged) recover(workspace, next) else schedule(workspace)
            }
        }
    }

    /** Recovery encoding outlives the job pane that asked for it. A cancelled caller must not strand a PREPARING row. */
    private fun recover(
        workspace: Workspace,
        item: OutboxItem,
    ) = scope.launch(Dispatchers.IO) {
        try {
            if (photos.prepare(workspace, item, recovering = true)) schedule(workspace)
        } catch (_: ApiFailure) {
            // The row is flagged for recapture.
        } catch (_: StaleScope) {
            // The next activation of this membership resumes the staged input.
        } catch (_: StorageFailure) {
            // The staged input stays PREPARING. Startup or the next activation resumes it.
        }
    }

    private suspend fun reauthorize(
        workspace: Workspace,
        row: OutboxItem,
    ) {
        try {
            sender.verify(workspace, row)
        } catch (failure: ApiFailure) {
            if (failure.accessLost()) block(workspace, row.jobId)
            failure.retryAt?.let { deadline ->
                val until = deadline.toEpochMilli()
                store.replace(workspace, row, row.copy(nextRetryAtEpochMs = until, serverRetryAtEpochMs = until))
            }
            throw failure
        }
    }

    suspend fun discard(
        workspace: Workspace,
        id: String,
    ) = withContext(Dispatchers.IO) {
        val row = store.owned(workspace, id) ?: return@withContext
        if (row.state == OutboxState.UPLOADING || row.state == OutboxState.PREPARING) return@withContext
        if (store.replace(workspace, row, null)) photos.remove(row)
    }

    suspend fun block(
        workspace: Workspace,
        jobId: String,
    ) {
        store.block(workspace, jobId)
        notifications.emit(OutboxEvent(workspace.epoch, jobId, "", true))
    }

    override suspend fun leaveWorkspace(workspace: Workspace) {
        scheduler.cancel(workspace)
        photos.settleAll()
    }

    suspend fun clearDrafts() = withContext(Dispatchers.IO) { photos.clearDrafts() }

    override suspend fun clearAccount(userId: String) {
        photos.clearTemporary(userId)
        clearDrafts()
    }

    override suspend fun pendingWork(userId: String): PendingWork = store.counts(userId)

    private companion object {
        const val MAX_NOTE_LENGTH = 4_000
    }
}

package com.sankrav.garage

import android.content.ContextWrapper
import androidx.room.Room
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.db.RoomTransactor
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.outbox.OutboxDao
import com.sankrav.garage.core.outbox.OutboxFiles
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxStore
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.outbox.PhotoQueue
import com.sankrav.garage.core.outbox.Preparer
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.Instant
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger

/** Durable staged input is flagged for recapture or finished, never silently dropped or stranded. */
internal class PhotoRecoveryTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val database = Room.inMemoryDatabaseBuilder<GarageDatabase>(context).build()
    private val dao = database.outbox()
    private val ws = testWorkspace()
    private val store = OutboxStore(dao, RoomTransactor(database)) { ws }
    private val directory = File(context.cacheDir, UUID.randomUUID().toString())
    private val files = OutboxFiles(directory)

    @After
    fun close() {
        database.close()
        directory.deleteRecursively()
    }

    @Test
    fun blockingAJobLeavesALiveReservationForItsCaptureToAbandon() =
        runTest {
            val capture = queue()
            val live = capture.reserve(ws, "job", "Damage", false, Instant.now())
            val sent = staged(ws.scope.ownerKey, ws.memberId).copy(state = OutboxState.WAITING, errorCode = null)
            store.insert(ws, sent)
            store.block(ws, "job")
            assertEquals(OutboxState.PREPARING, dao.find(live.id)?.state)
            assertEquals(OutboxState.BLOCKED, dao.find(sent.id)?.state)
            capture.abandon(live)
            assertEquals(null, dao.find(live.id))
        }

    @Test
    fun startupFlagsBlockedStagedPhotoWithoutInputForRecapture() =
        runTest {
            val row = queue().reserve(ws, "job", "Damage", false, Instant.now())
            dao.update(row.copy(state = OutboxState.BLOCKED))
            queue().recover()
            val flagged = dao.find(row.id)
            assertEquals(OutboxState.FAILED, flagged?.state)
            assertEquals("Photo.FileMissing", flagged?.errorCode)
        }

    @Test
    fun recoveryWithMissingInputFlagsTheRowInsteadOfDeletingIt() =
        runTest {
            val row = queue().reserve(ws, "job", "Damage", false, Instant.now())
            val error = runCatching { queue().prepare(ws, row, recovering = true) }.exceptionOrNull()
            assertEquals("Photo.FileMissing", (error as ApiFailure).code)
            assertEquals(OutboxState.FAILED, dao.find(row.id)?.state)
            assertEquals("Photo.FileMissing", dao.find(row.id)?.errorCode)
            val live = queue().reserve(ws, "job", "Damage", false, Instant.now())
            assertTrue(runCatching { queue().prepare(ws, live) }.exceptionOrNull() is ApiFailure)
            assertEquals(null, dao.find(live.id))
        }

    @Test
    fun manualRetryOfStagedInputFinishesAfterTheCallerIsCancelled() =
        runBlocking {
            val outboxScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            JobsFixture(FakeGarage { _, _ -> null }, "Adviser").use { fixture ->
                val workspace = fixture.workspace
                val isolated =
                    object : ContextWrapper(context) {
                        override fun getFilesDir() = directory
                    }
                val api = GarageApi(fixture.server.baseUrl, "test")
                val outbox = Outbox(isolated, database, fixture.session, api, outboxScope)
                val started = CompletableDeferred<Unit>()
                val gate = CompletableDeferred<Unit>()
                outbox.preparer = { row, raw, full, preview ->
                    started.complete(Unit)
                    gate.await()
                    full.writeText(raw.readText())
                    preview.writeText("thumb")
                    row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
                }
                val row = staged(workspace.scope.ownerKey, workspace.memberId)
                val outboxFiles = OutboxFiles(File(directory, "outbox"))
                outboxFiles.createDirectory(row)
                outboxFiles.raw(row).writeText("original")
                OutboxStore(dao, RoomTransactor(database)) { workspace }.insert(workspace, row)
                val caller = launch(Dispatchers.IO) { outbox.retry(workspace, row.id) }
                started.await()
                caller.cancelAndJoin()
                gate.complete(Unit)
                withTimeout(10_000) {
                    while (dao.find(row.id)?.state != OutboxState.WAITING || outboxFiles.raw(row).exists()) delay(20)
                }
                assertFalse(outboxFiles.raw(row).exists())
                assertEquals("original", outboxFiles.full(row).readText())
            }
            outboxScope.cancel()
        }

    @Test
    fun manualRetryCancelledAsRoomCommitsStillEncodes() =
        runBlocking {
            val outboxScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            JobsFixture(FakeGarage { _, _ -> null }, "Adviser").use { fixture ->
                val workspace = fixture.workspace
                val caller = CompletableDeferred<Job>()
                // The caller is cancelled inside the transaction that commits PREPARING, so Room commits first.
                val committing =
                    object : OutboxDao by dao {
                        override suspend fun update(item: OutboxItem) {
                            dao.update(item)
                            if (item.state == OutboxState.PREPARING) caller.await().cancel()
                        }
                    }
                val api = GarageApi(fixture.server.baseUrl, "test")
                val outbox = Outbox(isolated(), database, fixture.session, api, outboxScope, committing)
                outbox.preparer = copying()
                val row = stage(workspace, staged(workspace.scope.ownerKey, workspace.memberId))
                val retry = launch(Dispatchers.IO, start = CoroutineStart.LAZY) { outbox.retry(workspace, row.id) }
                caller.complete(retry)
                retry.start()
                retry.join()
                assertTrue(retry.isCancelled)
                withTimeout(10_000) {
                    while (dao.find(row.id)?.state != OutboxState.WAITING) delay(20)
                }
            }
            outboxScope.cancel()
        }

    @Test
    fun foregroundWakeResumesInputStrandedByAStorageFailure() =
        runBlocking {
            val outboxScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            JobsFixture(FakeGarage { _, _ -> null }, "Adviser").use { fixture ->
                val workspace = fixture.workspace
                val api = GarageApi(fixture.server.baseUrl, "test")
                val outbox = Outbox(isolated(), database, fixture.session, api, outboxScope)
                val attempts = AtomicInteger()
                val encode = copying()
                outbox.preparer = { row, raw, full, preview ->
                    if (attempts.getAndIncrement() == 0) throw StorageFailure()
                    encode(row, raw, full, preview)
                }
                val pending = staged(workspace.scope.ownerKey, workspace.memberId)
                val row = stage(workspace, pending.copy(state = OutboxState.PREPARING, errorCode = null))
                outbox.start()
                withTimeout(10_000) {
                    while (attempts.get() == 0) delay(20)
                }
                assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
                assertTrue(outbox.raw(row).isFile)
                outbox.wake()
                assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
                assertFalse(outbox.raw(row).exists())
            }
            outboxScope.cancel()
        }

    private fun isolated() =
        object : ContextWrapper(context) {
            override fun getFilesDir() = directory
        }

    private suspend fun stage(
        workspace: Workspace,
        row: OutboxItem,
    ): OutboxItem {
        val outboxFiles = OutboxFiles(File(directory, "outbox"))
        outboxFiles.createDirectory(row)
        outboxFiles.raw(row).writeText("original")
        OutboxStore(dao, RoomTransactor(database)) { workspace }.insert(workspace, row)
        return row
    }

    private fun copying(): Preparer =
        { row, raw, full, preview ->
            full.writeText(raw.readText())
            preview.writeText("thumb")
            row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
        }

    private fun staged(
        owner: String,
        member: String,
    ): OutboxItem {
        val id = UUID.randomUUID().toString()
        return OutboxItem(
            id = id,
            ownerKey = owner,
            memberId = member,
            jobId = "job",
            itemType = OutboxType.PHOTO,
            state = OutboxState.FAILED,
            createdAtEpochMs = 0,
            errorCode = "Job.Closed",
            photoKind = "Damage",
            takenAtIso = Instant.now().toString(),
            photoFilePath = "retry/$id.jpg",
            previewFilePath = "retry/${id}_preview.jpg",
        )
    }

    private fun queue() =
        PhotoQueue(store, files) { row, raw, full, preview ->
            full.writeText(raw.readText())
            preview.writeText("thumb")
            row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
        }
}

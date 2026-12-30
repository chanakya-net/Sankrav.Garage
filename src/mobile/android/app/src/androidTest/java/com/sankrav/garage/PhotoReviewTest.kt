package com.sankrav.garage

import android.content.ContextWrapper
import androidx.room.Room
import androidx.test.platform.app.InstrumentationRegistry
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
import com.sankrav.garage.core.outbox.PhotoQueue
import com.sankrav.garage.core.outbox.PhotoReview
import com.sankrav.garage.core.outbox.awaitsAnswer
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.awaitCancellation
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
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.Instant
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList

/** A photo waits for an answer without ever being lost, sent twice or kept for good. */
internal class PhotoReviewTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val database = Room.inMemoryDatabaseBuilder<GarageDatabase>(context).build()
    private val dao = database.outbox()
    private val ws = testWorkspace()
    private val store = OutboxStore(dao, RoomTransactor(database)) { ws }
    private val directory = File(context.cacheDir, UUID.randomUUID().toString())
    private val files = OutboxFiles(directory)
    private var drawn = "plain"
    private val review = Review()
    private val queue =
        PhotoQueue(store, files, review) { row, _, full, preview ->
            full.writeText(drawn)
            preview.writeText("thumb")
            row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
        }

    @After
    fun close() {
        database.close()
        directory.deleteRecursively()
    }

    private suspend fun taken(
        kind: String = "Damage",
        job: String = "job",
    ): OutboxItem {
        val row = queue.reserve(ws, job, kind, false, Instant.now())
        files.raw(row).writeText("original")
        assertTrue(queue.prepare(ws, row))
        return checkNotNull(dao.find(row.id))
    }

    private suspend fun due(at: Long = System.currentTimeMillis()) = dao.due(ws.scope.ownerKey, ws.memberId, at, 10).map { it.id }

    @Test
    fun aHeldPhotoIsSentByItselfWhenNobodyAnswers() =
        runTest {
            val row = taken()
            assertTrue(row.awaitsAnswer())
            assertTrue(due().isEmpty())
            assertTrue(queue.ask(ws, row.id) {})
            assertEquals(listOf(row.id), due(System.currentTimeMillis() + 601_000))
        }

    @Test
    fun otherCategoriesAreNeverHeld() =
        runTest {
            val row = taken("Inside")
            assertEquals(listOf(row.id), due())
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun noSendsThePhotoAsItIs() =
        runTest {
            val row = taken()
            queue.settle(row.id)
            assertEquals(listOf(row.id), due())
            assertEquals("plain", files.full(row).readText())
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun yesDrawsThePhotoAgainFromItsOriginalAndAsksNothingMore() =
        runTest {
            val row = taken()
            val staged = checkNotNull(queue.redraw(ws, row.id))
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            assertEquals("original", files.raw(row).readText())
            drawn = "with a confirmed mark"
            assertTrue(queue.prepare(ws, staged, recovering = true))
            assertEquals(drawn, files.full(row).readText())
            assertEquals(listOf(row.id), due())
            assertFalse(files.raw(row).exists())
            assertEquals(listOf(row.id), review.forgotten)
        }

    @Test
    fun anAnswerAfterSendingMayHaveStartedChangesNothing() =
        runTest {
            val row = taken()
            dao.update(row.copy(nextRetryAtEpochMs = 1))
            assertFalse(queue.ask(ws, row.id) {})
            assertNull(queue.redraw(ws, row.id))
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertEquals("plain", files.full(row).readText())
        }

    /** The server may already have the first version, so not even a clock set back may open it for changes again. */
    @Test
    fun aCancelledSendNeverBecomesEditableAgain() =
        runTest {
            val row = taken()
            assertTrue(queue.ask(ws, row.id) {})
            val later = System.currentTimeMillis() + 601_000
            val claim = store.claim(ws, later, 1).single()
            dao.release(ws.scope.ownerKey, ws.memberId, listOf(checkNotNull(claim.claimId)))
            val released = checkNotNull(dao.find(row.id))
            assertEquals(OutboxState.WAITING, released.state)
            assertEquals(0, released.attemptCount)
            assertFalse(released.awaitsAnswer(now = 0))
            assertNull(queue.redraw(ws, row.id))
            assertEquals("plain", files.full(row).readText())
        }

    @Test
    fun savingTheIntakeEndsTheWait() =
        runTest {
            val row = taken(job = "intake:1:2")
            assertEquals(1, dao.attach(ws.scope.ownerKey, ws.memberId, "intake:1:2", "job"))
            assertEquals(listOf(row.id), due())
            assertFalse(queue.ask(ws, row.id) {})
        }

    @Test
    fun aRestartSendsAHeldPhotoAtOnceButKeepsOtherWaits() =
        runTest {
            val row = taken()
            assertTrue(queue.ask(ws, row.id) {})
            val later = System.currentTimeMillis() + 300_000
            val failed = taken("Inside").copy(attemptCount = 1, nextRetryAtEpochMs = later).also { dao.update(it) }
            val limited = taken("Inside").copy(nextRetryAtEpochMs = later, serverRetryAtEpochMs = later).also { dao.update(it) }
            PhotoQueue(store, files) { item, _, _, _ -> item }.recover()
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertTrue(files.full(row).exists())
            assertFalse(files.raw(row).exists())
            assertEquals(listOf(row.id), due())
            assertEquals(later, dao.find(failed.id)?.nextRetryAtEpochMs)
            assertEquals(later, dao.find(limited.id)?.nextRetryAtEpochMs)
        }

    @Test
    fun aRemovedPhotoLeavesNothingBehind() =
        runTest {
            val row = taken()
            dao.delete(row)
            queue.remove(row)
            assertNull(queue.held(row.id))
            assertEquals(listOf(row.id), review.forgotten)
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun theOutboxLooksAgainAsksAndDrawsWhatWasConfirmed() =
        outbox(review) { outbox, workspace ->
            val asked = outbox.take(workspace, "Damage")
            val plain = outbox.take(workspace, "Outside")
            // Nothing to ask about the second one, so it is free to go. The first one waits.
            until { dao.find(plain.id)?.nextRetryAtEpochMs == null }
            until { asked.id in review.shown }
            assertTrue((dao.find(asked.id)?.nextRetryAtEpochMs ?: 0) > System.currentTimeMillis() + 120_000)
            drawn = "with a confirmed mark"
            outbox.answer(workspace, asked.id, redraw = true)
            until { dao.find(asked.id)?.run { state == OutboxState.WAITING && nextRetryAtEpochMs == null } == true }
            assertEquals(drawn, outbox.full(asked).readText())
            until { !outbox.raw(asked).exists() }
        }

    /** Nothing in the queue changes here by itself, as without a connection. */
    @Test
    fun theWaitEndsWithoutAnAnswer() {
        val short = Review(answerMs = 300)
        outbox(short) { outbox, workspace ->
            val row = outbox.take(workspace, "Damage")
            until { row.id in short.shown }
            until { row.id in short.forgotten && !outbox.raw(row).exists() }
            until { dao.find(row.id)?.nextRetryAtEpochMs == null }
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
        }
    }

    @Test
    fun aLookThatEndsAfterSignOutAsksNothing() {
        val gate = CompletableDeferred<Unit>()
        val slow = Review(gate = gate)
        outbox(slow) { outbox, workspace ->
            val row = outbox.take(workspace, "Damage")
            until { slow.started }
            outbox.leaveWorkspace(workspace)
            assertFalse(outbox.raw(row).exists())
            assertNull(dao.find(row.id)?.nextRetryAtEpochMs)
            gate.complete(Unit)
            until { slow.ended }
            delay(200)
            assertTrue(slow.shown.isEmpty())
        }
    }

    /** The job is closed after the photo is stored, but before its upload is planned. */
    @Test
    fun aCaptureCancelledRightAfterItsCommitStillGetsItsLook() {
        val short = Review(answerMs = 300)
        val planning = CompletableDeferred<Unit>()
        val slow =
            object : OutboxDao by dao {
                override suspend fun next(
                    owner: String,
                    member: String,
                ): Long? {
                    if (planning.complete(Unit)) awaitCancellation()
                    return dao.next(owner, member)
                }
            }
        outbox(short, slow) { outbox, workspace ->
            val row = outbox.reserve(workspace, "job", "Damage", false, Instant.now())
            outbox.raw(row).writeText("original")
            val capture = launch { outbox.prepare(workspace, row) }
            planning.await()
            capture.cancelAndJoin()
            outbox.abandon(row)
            until { row.id in short.shown }
            until { row.id in short.forgotten && !outbox.raw(row).exists() }
            until { dao.find(row.id)?.run { state == OutboxState.WAITING && nextRetryAtEpochMs == null } == true }
        }
    }

    /** During an import the question can be answered before the capture itself has ended. */
    @Test
    fun aCaptureThatEndsLateCannotDeleteAPhotoThatIsDrawnAgain() =
        runTest {
            val row = queue.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            assertTrue(queue.prepare(ws, row))
            val staged = checkNotNull(queue.redraw(ws, row.id))
            queue.abandon(row)
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            drawn = "with a confirmed mark"
            assertTrue(queue.prepare(ws, staged, recovering = true))
            assertEquals(drawn, files.full(row).readText())
        }

    @Test
    fun aCaptureThatEndsBeforeItsPhotoIsPreparedLeavesNothing() =
        runTest {
            val row = queue.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            queue.clearTemporary("*")
            queue.abandon(row)
            assertNull(dao.find(row.id))
            assertFalse(files.raw(row).exists())
        }

    /** Its user saw it fail and takes it again, so the first one must not be sent as well. */
    @Test
    fun aCancelledCaptureIsRemovedEvenIfTheFirstTryFails() =
        runTest {
            var broken = true
            val failing =
                object : OutboxDao by dao {
                    override suspend fun abandon(
                        id: String,
                        owner: String,
                        member: String,
                    ): Int {
                        if (broken) throw StorageFailure().also { broken = false }
                        return dao.abandon(id, owner, member)
                    }
                }
            val encoding = CompletableDeferred<Unit>()
            val queue =
                PhotoQueue(OutboxStore(failing, RoomTransactor(database)) { ws }, files, review) { _, _, _, _ ->
                    encoding.complete(Unit)
                    awaitCancellation()
                }
            val row = queue.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            val capture =
                launch {
                    try {
                        queue.prepare(ws, row)
                    } catch (_: StorageFailure) {
                        // The capture shows it as failed.
                    }
                }
            encoding.await()
            capture.cancelAndJoin()
            assertFalse(broken)
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            queue.abandon(row)
            queue.resume(ws)
            assertNull(dao.find(row.id))
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun anAnswerThatCannotBeStoredIsAskedForAgain() {
        var full = true
        val broken =
            object : OutboxDao by dao {
                override suspend fun update(item: OutboxItem) {
                    if (full && item.state == OutboxState.PREPARING && item.id in review.shown) throw StorageFailure()
                    dao.update(item)
                }
            }
        outbox(review, broken) { outbox, workspace ->
            val row = outbox.take(workspace, "Damage")
            until { row.id in review.shown }
            outbox.answer(workspace, row.id, redraw = true)
            until { row.id in review.reopened }
            assertTrue(checkNotNull(dao.find(row.id)).awaitsAnswer())
            full = false
            drawn = "with a confirmed mark"
            outbox.answer(workspace, row.id, redraw = true)
            until { dao.find(row.id)?.run { state == OutboxState.WAITING && nextRetryAtEpochMs == null } == true }
            assertEquals(drawn, outbox.full(row).readText())
        }
    }

    private fun outbox(
        review: Review,
        dao: OutboxDao = this.dao,
        block: suspend CoroutineScope.(Outbox, Workspace) -> Unit,
    ) = runBlocking {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        JobsFixture(FakeGarage { _, _ -> null }, "Adviser").use { fixture ->
            val isolated =
                object : ContextWrapper(context) {
                    override fun getFilesDir() = directory
                }
            val outbox = Outbox(isolated, database, fixture.session, GarageApi(fixture.server.baseUrl, "test"), scope, dao)
            outbox.preparer = { row, _, full, preview ->
                full.writeText(drawn)
                preview.writeText("thumb")
                row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
            }
            outbox.review = review
            block(outbox, fixture.workspace)
        }
        scope.cancel()
    }

    private suspend fun Outbox.take(
        workspace: Workspace,
        kind: String,
    ): OutboxItem {
        val row = reserve(workspace, "job", kind, false, Instant.now())
        raw(row).writeText("original")
        assertTrue(prepare(workspace, row))
        return row
    }

    private suspend fun until(done: suspend () -> Boolean) =
        withTimeout(10_000) {
            while (!done()) delay(20)
        }

    /** Has a question about every Damage photo and none about the others. */
    private class Review(
        override val answerMs: Long = 600_000,
        private val gate: CompletableDeferred<Unit>? = null,
    ) : PhotoReview {
        val shown = CopyOnWriteArrayList<String>()
        val forgotten = CopyOnWriteArrayList<String>()
        val reopened = CopyOnWriteArrayList<String>()

        @Volatile var started = false

        @Volatile var ended = false

        override fun wants(item: OutboxItem) = item.photoKind != "Inside"

        override suspend fun look(
            item: OutboxItem,
            raw: File,
        ): (() -> Unit)? {
            started = true
            gate?.await()
            ended = true
            return if (item.photoKind == "Damage") ({ shown += item.id }) else null
        }

        override fun forget(id: String) {
            forgotten += id
        }

        override fun reopen(id: String) {
            reopened += id
        }
    }
}

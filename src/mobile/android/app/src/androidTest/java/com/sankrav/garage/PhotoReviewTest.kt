package com.sankrav.garage

import android.content.ContextWrapper
import androidx.room.Room
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.db.RoomTransactor
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.outbox.OutboxFiles
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxStore
import com.sankrav.garage.core.outbox.PhotoQueue
import com.sankrav.garage.core.outbox.PhotoReview
import com.sankrav.garage.core.outbox.awaitsAnswer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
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
    private val queue =
        PhotoQueue(store, files, holds = { it.photoKind == "Damage" }) { row, _, full, preview ->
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
            assertTrue(queue.ask(ws, row.id))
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
            assertNull(queue.release(ws, row.id, redraw = false))
            assertEquals(listOf(row.id), due())
            assertEquals("plain", files.full(row).readText())
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun yesDrawsThePhotoAgainFromItsOriginalAndAsksNothingMore() =
        runTest {
            val row = taken()
            val staged = checkNotNull(queue.release(ws, row.id, redraw = true))
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            assertEquals("original", files.raw(row).readText())
            drawn = "with a confirmed mark"
            assertTrue(queue.prepare(ws, staged, recovering = true))
            assertEquals(drawn, files.full(row).readText())
            assertEquals(listOf(row.id), due())
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun anAnswerAfterSendingMayHaveStartedChangesNothing() =
        runTest {
            val row = taken()
            dao.update(row.copy(nextRetryAtEpochMs = 1))
            assertFalse(queue.ask(ws, row.id))
            assertNull(queue.release(ws, row.id, redraw = true))
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertEquals("plain", files.full(row).readText())
        }

    @Test
    fun savingTheIntakeEndsTheWait() =
        runTest {
            val row = taken(job = "intake:1:2")
            assertEquals(1, dao.attach(ws.scope.ownerKey, ws.memberId, "intake:1:2", "job"))
            assertEquals(listOf(row.id), due())
            assertFalse(queue.ask(ws, row.id))
        }

    @Test
    fun theOutboxLooksAgainAsksAndDrawsWhatWasConfirmed() =
        runBlocking {
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            JobsFixture(FakeGarage { _, _ -> null }, "Adviser").use { fixture ->
                val isolated =
                    object : ContextWrapper(context) {
                        override fun getFilesDir() = directory
                    }
                val outbox = Outbox(isolated, database, fixture.session, GarageApi(fixture.server.baseUrl, "test"), scope)
                outbox.preparer = { row, _, full, preview ->
                    full.writeText(drawn)
                    preview.writeText("thumb")
                    row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
                }
                outbox.review = Review(ask = "Damage")
                val rows =
                    listOf("Damage", "Outside").map { kind ->
                        val row = outbox.reserve(fixture.workspace, "job", kind, false, Instant.now())
                        outbox.raw(row).writeText("original")
                        assertTrue(outbox.prepare(fixture.workspace, row))
                        row.id
                    }
                // Nothing to ask about the second one, so it is free to go. The first one waits.
                until { dao.find(rows[1])?.nextRetryAtEpochMs == null }
                until { (dao.find(rows[0])?.nextRetryAtEpochMs ?: 0) > System.currentTimeMillis() + 120_000 }
                drawn = "with a confirmed mark"
                outbox.answer(fixture.workspace, rows[0], redraw = true)
                until { dao.find(rows[0])?.run { state == OutboxState.WAITING && nextRetryAtEpochMs == null } == true }
                val row = checkNotNull(dao.find(rows[0]))
                assertEquals(drawn, outbox.full(row).readText())
                until { !outbox.raw(row).exists() }
            }
            scope.cancel()
        }

    private suspend fun until(done: suspend () -> Boolean) =
        withTimeout(10_000) {
            while (!done()) delay(20)
        }

    private class Review(
        private val ask: String,
    ) : PhotoReview {
        override fun wants(item: OutboxItem) = true

        override suspend fun look(
            item: OutboxItem,
            raw: File,
        ) = item.photoKind == ask

        override fun forget(id: String) = Unit
    }

    @Test
    fun aRestartSendsAHeldPhotoAndRemovesItsOriginal() =
        runTest {
            val row = taken()
            PhotoQueue(store, files) { item, _, _, _ -> item }.recover()
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertTrue(files.full(row).exists())
            assertFalse(files.raw(row).exists())
        }
}

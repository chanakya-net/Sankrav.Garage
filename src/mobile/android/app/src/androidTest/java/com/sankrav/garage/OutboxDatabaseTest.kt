package com.sankrav.garage

import android.content.ContextWrapper
import androidx.room.Room
import androidx.room.testing.MigrationTestHelper
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.StaleScope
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
import com.sankrav.garage.core.outbox.afterFailure
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runTest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.File
import java.time.Instant
import java.util.UUID

internal class OutboxDatabaseTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val database = Room.inMemoryDatabaseBuilder<GarageDatabase>(context).build()
    private val dao = database.outbox()
    private val ws = testWorkspace()
    private var active = ws
    private val store = OutboxStore(dao, RoomTransactor(database)) { active }
    private val directory = File(context.cacheDir, UUID.randomUUID().toString())
    private val files = OutboxFiles(directory)

    @get:Rule
    val migrations = MigrationTestHelper(instrumentation, GarageDatabase::class.java)

    @After
    fun close() {
        database.close()
        directory.deleteRecursively()
    }

    @Test
    fun migrationKeepsExistingDraftAndSealedOperation() {
        val name = "outbox-migration.db"
        migrations.createDatabase(name, 1).use {
            it.execSQL(
                "INSERT INTO intake_drafts(owner_key,member_id,request_key,complaint,updated_at_epoch_ms) " +
                    "VALUES ('u:w','m','r','brakes',11)",
            )
            it.execSQL("INSERT INTO pending_operations VALUES ('u:w','m','r','OpenJob',NULL,X'0102',11,'Sending')")
        }
        migrations.runMigrationsAndValidate(name, 3, true).use { database ->
            database.query("SELECT complaint FROM intake_drafts WHERE request_key = 'r'").use {
                assertTrue(it.moveToFirst())
                assertEquals("brakes", it.getString(0))
            }
            database.query("SELECT hex(payload) FROM pending_operations WHERE operation_id = 'r'").use {
                assertTrue(it.moveToFirst())
                assertEquals("0102", it.getString(0))
            }
            database.query("SELECT * FROM outbox_items").use { assertEquals(0, it.count) }
        }
    }

    @Test
    fun upgradeFromSingleDeadlinePreservesOutstandingCooldownAndQueuedPayload() {
        val name = "outbox-deadline.db"
        migrations.createDatabase(name, 2).use {
            it.execSQL(
                "INSERT INTO outbox_items(id, owner_key, member_id, job_id, item_type, state, created_at_epoch_ms, " +
                    "attempt_count, next_retry_at_epoch_ms, error_code, note_body, gallery) VALUES " +
                    "('n','u:w','m','j','NOTE','WAITING',0,2,900000,'RateLimit.Exceeded','work',0)",
            )
        }
        migrations.runMigrationsAndValidate(name, 3, true).use { database ->
            database.query("SELECT note_body, server_retry_at_epoch_ms FROM outbox_items WHERE id = 'n'").use {
                assertTrue(it.moveToFirst())
                assertEquals("work", it.getString(0))
                assertEquals(900_000L, it.getLong(1))
            }
        }
    }

    @Test
    fun claimIsFifoAndOnlyCurrentLeaseCanRetire() =
        runTest {
            store.insert(ws, note("second", 20))
            store.insert(ws, note("first", 10))
            store.insert(ws, note("later", 5).copy(nextRetryAtEpochMs = 900_000))
            val first = store.claim(ws, 100, 1).single()
            assertEquals("first", first.id)
            val second = store.claim(ws, 101, 2).single()
            assertEquals("second", second.id)
            assertTrue(store.replace(ws, second, null))
            assertTrue(store.claim(ws, 102, 1).isEmpty())
            val due = requireNotNull(dao.next(ws.scope.ownerKey, ws.memberId))
            assertEquals(first.leaseUntilEpochMs, due)
            val recovered = store.claim(ws, due, 1).single()
            assertNotEquals(first.claimId, recovered.claimId)
            assertFalse(store.replace(ws, first, null))
            assertTrue(store.replace(ws, recovered, null))
            assertEquals(900_000L, dao.next(ws.scope.ownerKey, ws.memberId))
        }

    @Test
    fun blockInvalidatesClaimAndPreservesCooldownAndMembership() =
        runTest {
            store.insert(ws, note("a", 1))
            store.insert(ws, note("b", 2))
            dao.insert(note("replacement", 1).copy(memberId = "replacement"))
            val (a, b) = store.claim(ws, 100, 2)
            val limited = ApiFailure(429, retryAt = Instant.ofEpochMilli(200_000))
            assertTrue(store.replace(ws, a, a.afterFailure(limited, 100)))
            assertTrue(store.block(ws, b.jobId, b))
            assertFalse(store.replace(ws, b, null))
            val blocked = requireNotNull(dao.find(a.id))
            assertEquals(200_000L, blocked.nextRetryAtEpochMs)
            assertFalse(blocked.eligibleForRetry(199_999))
            assertTrue(blocked.eligibleForRetry(200_000))
            assertEquals(OutboxState.WAITING, dao.find("replacement")?.state)
            assertTrue(store.claim(ws, 300_000, 3).isEmpty())
            assertEquals(null, store.owned(ws, "replacement"))
            active = testWorkspace(2)
            val failure = runCatching { store.claim(ws, 400_000, 1) }.exceptionOrNull()
            assertTrue(failure is StaleScope)
        }

    @Test
    fun countsIncludeOtherWorkshopsWithoutExposingDataToAnotherUser() =
        runTest {
            for (state in OutboxState.entries) dao.insert(note(state.name, 0).copy(state = state))
            dao.insert(note("other-shop", 1).copy(ownerKey = "user-1:other", memberId = "other"))
            dao.insert(note("other-user", 0).copy(ownerKey = "user-10:other"))
            assertEquals(PendingWork(queued = 2, preparing = 1, uploading = 1, failed = 1, blocked = 1), store.counts("user-1"))
            assertEquals(5, dao.observe(ws.scope.ownerKey, ws.memberId).first().size)
            assertTrue(dao.observe(ws.scope.ownerKey, "replacement").first().isEmpty())
        }

    @Test
    fun recoveryUsesOnlyCompleteRawInputAndKeepsIsolatedFiles() =
        runTest {
            val first = queue()
            val item = first.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(item).writeText("original")
            files.full(item).writeText("partly compressed")
            val lost = first.reserve(ws, "job", "FuelGauge", false, Instant.now())
            val temp = File(files.raw(lost).path + ".tmp")
            temp.writeText("incomplete")
            val orphan = File(directory, "unreferenced.jpg")
            orphan.writeText("orphan")
            val restarted = queue()
            restarted.recover()
            assertFalse(temp.exists() || orphan.exists() || files.full(item).exists())
            assertEquals("Photo.FileMissing", dao.find(lost.id)?.errorCode)
            assertTrue(files.raw(item).exists())
            restarted.resume(ws)
            assertFalse(files.raw(item).exists())
            assertEquals(OutboxState.WAITING, dao.find(item.id)?.state)
            assertEquals("original", files.full(item).readText())
            queue().recover()
            assertTrue(files.full(item).exists() && files.preview(item).exists())
            files.preview(item).delete()
            queue().recover()
            assertEquals(OutboxState.FAILED, dao.find(item.id)?.state)
            assertEquals(null, dao.find(item.id)?.sha256Hex)
            assertFalse(files.full(item).exists())
        }

    @Test
    fun logoutDuringCompressionDropsLateResultAndReplacementCannotResume() =
        runTest {
            val replacement = ws.copy(workshop = ws.workshop.copy(memberId = "replacement"), epoch = 2)
            val outgoing =
                PhotoQueue(store, files) { row, _, full, preview ->
                    full.writeText("img")
                    preview.writeText("preview")
                    active = replacement
                    row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = 3)
                }
            val row = outgoing.reserve(ws, "job", "Outside", false, Instant.now())
            files.raw(row).writeText("ready")
            val pending = outgoing.reserve(ws, "job", "Outside", false, Instant.now())
            val partial = File(files.raw(pending).path + ".tmp")
            partial.writeText("incomplete")
            val outcome = runCatching { outgoing.prepare(ws, row) }.exceptionOrNull()
            assertTrue(outcome is StaleScope)
            outgoing.clearTemporary(ws.user.id)
            assertFalse(partial.exists())
            assertFalse(files.raw(row).exists() || files.full(row).exists() || files.preview(row).exists())
            val returning = queue()
            returning.resume(replacement)
            assertEquals(null, dao.find(row.id))
            assertEquals(null, store.owned(replacement, row.id))
            assertTrue(store.claim(replacement, Long.MAX_VALUE, 2).isEmpty())
            active = testWorkspace(3)
            returning.resume(active)
            assertEquals(null, dao.find(row.id))
            assertEquals(null, dao.find(pending.id))
        }

    @Test
    fun cancellationAndEpochChangeReleaseOnlyUnfinishedClaimsImmediately() =
        runTest {
            for (id in listOf("a", "b", "c")) store.insert(ws, note(id, 0))
            val inside = CompletableDeferred<Unit>()
            val job =
                launch {
                    store.withClaims<Unit>(ws, 3) { rows ->
                        assertTrue(store.replace(ws, rows[0], null))
                        dao.update(rows[1].copy(claimId = "other-worker"))
                        inside.complete(Unit)
                        awaitCancellation()
                    }
                }
            inside.await()
            active = testWorkspace(2)
            job.cancelAndJoin()
            assertEquals(null, dao.find("a"))
            assertEquals("other-worker", dao.find("b")?.claimId)
            assertEquals(OutboxState.WAITING, dao.find("c")?.state)
            assertEquals(null, dao.find("c")?.leaseUntilEpochMs)
            val failure =
                runCatching {
                    store.withClaims<Unit>(active, 1) { throw StaleScope() }
                }.exceptionOrNull()
            assertTrue(failure is StaleScope)
            assertEquals(OutboxState.WAITING, dao.find("c")?.state)
        }

    @Test
    fun invalidPreparationPropagatesTheReasonWithoutLeavingAQueueItem() =
        runTest {
            val queue =
                PhotoQueue(store, files) { _, _, full, _ ->
                    full.writeText("unfinished")
                    throw ApiFailure(400, "Photo.TooLarge")
                }
            val item = queue.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(item).writeText("source")
            val error = runCatching { queue.prepare(ws, item) }.exceptionOrNull()
            assertEquals("Photo.TooLarge", (error as ApiFailure).code)
            assertEquals(null, dao.find(item.id))
            assertFalse(files.raw(item).exists() || files.full(item).exists())
        }

    @Test
    fun cancellationOrStorageFailureAfterEncodingRemovesBothOutputsAndReservation() =
        runTest {
            val encoded = CompletableDeferred<Unit>()
            val queue =
                PhotoQueue(store, files) { row, _, full, preview ->
                    full.writeText("encoded")
                    preview.writeText("thumbnail")
                    if (row.gallery) throw StorageFailure()
                    encoded.complete(Unit)
                    awaitCancellation()
                }
            val picked = queue.reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(picked).writeText("original")
            assertTrue(runCatching { queue.prepare(ws, picked) }.exceptionOrNull() is StorageFailure)
            val camera = queue.reserve(ws, "job", "Outside", false, Instant.now())
            files.raw(camera).writeText("original")
            val pending = launch { queue.prepare(ws, camera) }
            encoded.await()
            pending.cancelAndJoin()
            assertTrue(dao.photos().isEmpty())
            assertTrue(directory.walkTopDown().none { it.isFile })
        }

    @Test
    fun startupReclaimsDeadProcessEvenBeforeExpiryAndNeverSweepsLiveWorkTwice() =
        runTest {
            val isolated =
                object : ContextWrapper(context) {
                    override fun getFilesDir() = directory
                }
            val secrets =
                object : SecretStore {
                    override suspend fun read(name: String): String? = null

                    override suspend fun write(
                        name: String,
                        value: String,
                    ) = Unit
                }
            val api = GarageApi("https://example.invalid/api/", "test")
            val session = SessionCoordinator(api, secrets, backgroundScope)
            val outbox = Outbox(isolated, database, session, api, backgroundScope)
            outbox.preparer = { row, _, _, _ -> row }
            store.insert(ws, note("orphan", 0))
            store.claim(ws, System.currentTimeMillis(), 1)
            outbox.start()
            assertEquals(OutboxState.WAITING, dao.find("orphan")?.state)
            val current = store.claim(ws, System.currentTimeMillis(), 1).single()
            val writer = File(directory, "outbox/writer.tmp")
            writer.parentFile?.mkdirs()
            writer.writeText("active")
            outbox.start()
            assertTrue(writer.exists())
            assertEquals(current, dao.find("orphan"))
        }

    @Test
    fun cancelledRecoveryRetainsPrivateInputForTheOriginalMemberOnly() =
        runTest {
            val row = queue().reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            val encoded = CompletableDeferred<Unit>()
            val recovered =
                PhotoQueue(store, files) { _, _, full, preview ->
                    full.writeText("partial")
                    preview.writeText("partial")
                    encoded.complete(Unit)
                    awaitCancellation()
                }
            val recovery = launch { recovered.resume(ws) }
            encoded.await()
            recovery.cancelAndJoin()
            recovered.clearTemporary(ws.user.id)
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            assertFalse(files.full(row).exists() || files.preview(row).exists())
            assertEquals("original", files.raw(row).readText())
            active = ws.copy(workshop = ws.workshop.copy(memberId = "replacement"), epoch = 2)
            queue().resume(active)
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            active = testWorkspace(3)
            queue().resume(active)
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertEquals("original", files.full(row).readText())
            assertFalse(files.raw(row).exists())
        }

    @Test
    fun staleStagedRetryKeepsRawAndInvalidEvidenceIsFlaggedForRecapture() =
        runTest {
            val row = queue().reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            val stale =
                PhotoQueue(store, files) { _, _, full, _ ->
                    full.writeText("partial")
                    throw StaleScope()
                }
            val stopped = runCatching { stale.prepare(ws, row, recovering = true) }.exceptionOrNull()
            assertTrue(stopped is StaleScope)
            assertTrue(files.raw(row).isFile)
            assertFalse(files.full(row).exists())
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            val invalid = PhotoQueue(store, files) { _, _, _, _ -> throw ApiFailure(400, "Photo.InvalidEvidence") }
            invalid.resume(ws)
            assertFalse(files.raw(row).exists())
            val flagged = dao.find(row.id)
            assertEquals(OutboxState.FAILED, flagged?.state)
            assertEquals("Photo.InvalidEvidence", flagged?.errorCode)
            assertFalse(flagged?.canRetry ?: true)
        }

    @Test
    fun recoveryStorageFailureKeepsStagedInputForTheNextAttempt() =
        runTest {
            val row = queue().reserve(ws, "job", "Damage", true, Instant.now())
            files.raw(row).writeText("original")
            val full =
                PhotoQueue(store, files) { _, _, output, _ ->
                    output.writeText("partial")
                    throw StorageFailure()
                }
            assertTrue(runCatching { full.prepare(ws, row, recovering = true) }.exceptionOrNull() is StorageFailure)
            assertEquals(OutboxState.PREPARING, dao.find(row.id)?.state)
            assertEquals(null, dao.find(row.id)?.errorCode)
            assertEquals("original", files.raw(row).readText())
            assertFalse(files.full(row).exists())
            queue().resume(ws)
            assertEquals(OutboxState.WAITING, dao.find(row.id)?.state)
            assertEquals("original", files.full(row).readText())
        }

    @Test
    fun staleScopeSurvivesClaimReleaseFailure() =
        runTest {
            val broken =
                object : OutboxDao by dao {
                    override suspend fun release(
                        owner: String,
                        member: String,
                        claims: List<String>,
                    ): Unit = throw StorageFailure()
                }
            val owner = OutboxStore(broken, RoomTransactor(database)) { ws }
            owner.insert(ws, note("n", 0))
            val stopped = StaleScope()
            val error = runCatching { owner.withClaims<Unit>(ws, 1) { throw stopped } }.exceptionOrNull()
            assertTrue(error === stopped)
            assertTrue(stopped.suppressed.single() is StorageFailure)
        }

    private fun queue() =
        PhotoQueue(store, files) { row, raw, full, preview ->
            full.writeText(raw.readText())
            preview.writeText("thumb")
            row.copy(sha256Hex = "a".repeat(64), width = 1, height = 1, bytes = full.length().toInt())
        }

    private fun note(
        id: String,
        at: Long,
    ) = OutboxItem(
        id,
        ws.scope.ownerKey,
        ws.memberId,
        "job",
        OutboxType.NOTE,
        OutboxState.WAITING,
        createdAtEpochMs = at,
        noteBody = "Text",
    )
}

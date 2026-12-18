package com.sankrav.garage

import androidx.room.Room
import androidx.room.testing.MigrationTestHelper
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.OperationSummary
import com.sankrav.garage.core.db.RoomTransactor
import com.sankrav.garage.core.db.Submission
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.storage.KeystoreAead
import kotlinx.coroutines.test.runTest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.net.SocketTimeoutException

internal class LocalDatabaseTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val database = Room.inMemoryDatabaseBuilder<GarageDatabase>(instrumentation.targetContext).build()
    private val first = MemberScope("user-1", "workshop-a", "member-a")
    private val second = MemberScope("user-1", "workshop-b", "member-b")
    private val other = MemberScope("user-2", "workshop-a", "member-c")

    @get:Rule
    val migrations = MigrationTestHelper(instrumentation, GarageDatabase::class.java)

    @After
    fun close() {
        database.close()
    }

    private fun journal() =
        OperationJournal(database.operations(), database.drafts(), KeystoreAead("garage-journal-test"), RoomTransactor(database))

    @Test
    fun draftsAreScopedByAccountWorkshopAndMember() =
        runTest {
            val drafts = IntakeDraftStore(database.drafts(), database.operations())
            val mine = drafts.open(first)
            assertEquals(mine.requestKey, drafts.open(first).requestKey)
            assertNull(drafts.load(first.copy(memberId = "member-replacement")))
            drafts.open(second)
            drafts.open(other)
            assertEquals(2, database.drafts().listAccount(MemberScope.accountPrefix("user-1")).size)
        }

    @Test
    fun signOutDropsDraftsButKeepsUnresolvedOperations() =
        runTest {
            val drafts = IntakeDraftStore(database.drafts(), database.operations())
            val draft = drafts.open(first)
            drafts.open(second)
            drafts.open(other)
            val summary = OperationSummary("KA01AB1234", "Swift", "Ravi")
            val operation = NewOperation(draft.requestKey, CommandType.OpenJob, null, "{}", summary)
            val outcome =
                journal().submit(first, operation, {
                    throw NetworkFailure(SocketTimeoutException())
                }, { true })
            assertEquals(Submission.Uncertain(), outcome)
            LocalDataCleanup(database.drafts(), database.operations()).clearAccount("user-1")
            assertNull(drafts.load(first))
            assertNull(drafts.load(second))
            val recovered = journal().entries(first).single()
            assertEquals(summary, recovered.summary)
            assertEquals("{}", recovered.body)
            assertTrue(journal().entries(other).isEmpty())
            assertTrue(journal().entries(first.copy(memberId = "replacement")).isEmpty())
            assertNotNull(drafts.load(other))
            assertEquals(1, database.operations().countAccount(MemberScope.accountPrefix("user-1")))
        }

    @Test
    fun onlyConfirmedJobsReleaseIntakePhotosToWorkers() =
        runTest {
            val drafts = IntakeDraftStore(database.drafts(), database.operations())
            val draft = drafts.open(first).copy(vehicleId = "v1", estimate = "1250")
            assertTrue(drafts.save(draft))
            assertEquals("1250", drafts.load(first)?.estimate)
            val dao = database.outbox()
            val row =
                OutboxItem("photo", first.ownerKey, first.memberId, draft.photoTarget, OutboxType.PHOTO, OutboxState.WAITING, 1)
            dao.insert(row)
            assertTrue(dao.orphanDrafts().isEmpty())
            assertTrue(dao.due(first.ownerKey, first.memberId, 2, 1).isEmpty())
            assertNull(dao.next(first.ownerKey, first.memberId))
            val operation = NewOperation(draft.requestKey, CommandType.OpenJob, null, "{}")
            val result = journal().submit(first, operation, { throw NetworkFailure(SocketTimeoutException()) }, { true })
            assertEquals(Submission.Uncertain(), result)
            LocalDataCleanup(database.drafts(), database.operations()).clearAccount(first.userId)
            assertTrue(dao.orphanDrafts().isEmpty())
            assertTrue(dao.due(first.ownerKey, first.memberId, 2, 1).isEmpty())
            journal().submit(
                first,
                operation,
                { "confirmed" },
                { true },
                { dao.attach(first.ownerKey, first.memberId, draft.photoTarget, it) },
            )
            assertEquals("confirmed", dao.due(first.ownerKey, first.memberId, 2, 1).single().jobId)
        }

    @Test
    fun confirmedOperationRetiresWithItsDraft() =
        runTest {
            val drafts = IntakeDraftStore(database.drafts(), database.operations())
            val draft = drafts.open(first)
            val body = """{"requestKey":"${draft.requestKey}","customerId":"c1"}"""
            val result =
                journal().submit(first, NewOperation(draft.requestKey, CommandType.OpenJob, null, body), { it }, { true })
            assertEquals(Submission.Confirmed(body), result)
            assertNull(drafts.load(first))
            assertTrue(journal().unresolved(first).isEmpty())
        }

    @Test
    fun recordIsSealedAndRecoveredAfterInterruption() =
        runTest {
            val body = """{"customerName":"Private Person"}"""
            try {
                journal().submit(first, NewOperation("op-1", CommandType.OpenJob, null, body), { error("process died") }, { true })
            } catch (_: IllegalStateException) {
                // A handled failure is already uncertain. Real process death leaves the record as it was while sending.
            }
            assertEquals(OperationState.Uncertain, journal().find(first, "op-1")?.state)
            database.operations().updateState(first.ownerKey, first.memberId, "op-1", OperationState.Sending.name)
            val stored = database.operations().find(first.ownerKey, first.memberId, "op-1")!!
            assertFalse(stored.payload.decodeToString().contains("Private"))
            assertEquals(1, journal().recoverInterrupted())
            val recovered = journal().find(first, "op-1")!!
            assertEquals(OperationState.Uncertain, recovered.state)
            assertEquals(body, recovered.body)
            assertNull(journal().find(second, "op-1"))
        }

    @Test
    fun exportedSchemaCreatesVersionOne() {
        migrations.createDatabase("schema-check.db", 1).use { db ->
            db.query("SELECT name FROM sqlite_master WHERE type = 'table' AND name IN ('intake_drafts', 'pending_operations')").use {
                assertEquals(2, it.count)
            }
        }
    }
}

package com.sankrav.garage

import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.IntakeDraftEntity
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.fail
import org.junit.Test

/** Local storage failures are typed and never leave a journal record claiming it is still sending. */
internal class JournalResilienceTest {
    private val scope = MemberScope(USER, WORKSHOP_A, MEMBER_A)
    private val operations = FakeOperationDao()
    private val drafts = FakeDraftDao()
    private val journal = OperationJournal(operations, drafts, XorCipher(), FakeTransactor())

    private fun expectStorageFailure(block: suspend () -> Unit) {
        try {
            runBlocking { block() }
            fail("Expected StorageFailure")
        } catch (_: StorageFailure) {
            // Expected: Room errors surface as the typed storage failure.
        }
    }

    @Test
    fun unexpectedSendFailureLeavesTheRecordUncertain() {
        try {
            runBlocking {
                journal.submit(scope, NewOperation("op-1", CommandType.OpenJob, null, "{}"), { error("bug") }, { true })
            }
            fail("Expected the unexpected failure to surface")
        } catch (_: IllegalStateException) {
            // Rethrown after the record was marked.
        }
        assertEquals(
            OperationState.Uncertain.name,
            operations.rows.values
                .single()
                .state,
        )
    }

    @Test
    fun rejectingAcceptCheckThatThrowsLeavesTheRecordUncertain() {
        try {
            runBlocking {
                journal.submit(scope, NewOperation("op-2", CommandType.OpenJob, null, "{}"), { "sent" }, { error("bug") })
            }
            fail("Expected the unexpected failure to surface")
        } catch (_: IllegalStateException) {
            // Rethrown after the record was marked.
        }
        assertEquals(
            OperationState.Uncertain.name,
            operations.rows.values
                .single()
                .state,
        )
    }

    @Test
    fun roomFailuresSurfaceAsStorageFailure() {
        val store = IntakeDraftStore(drafts, operations)
        drafts.failing = true
        expectStorageFailure { store.open(scope) }
        drafts.failing = false
        operations.failing = true
        var sent = false
        expectStorageFailure {
            journal.submit(scope, NewOperation("op-3", CommandType.OpenJob, null, "{}"), { sent = true }, { true })
        }
        expectStorageFailure { journal.recoverInterrupted() }
        assertFalse(sent)
    }

    @Test
    fun signOutCountIgnoresUntouchedDrafts() {
        fun draft(
            workshop: String,
            member: String,
            customer: String? = null,
            complaint: String? = null,
        ) = IntakeDraftEntity(
            "$USER:$workshop",
            member,
            "key-$member",
            customer,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            complaint,
            null,
            null,
            null,
            null,
            0,
        )
        listOf(
            draft(WORKSHOP_A, MEMBER_A),
            draft(WORKSHOP_B, MEMBER_B, complaint = "   "),
            draft("other", "member-3", customer = "c1"),
        ).forEach { drafts.rows[it.ownerKey to it.memberId] = it }
        val work = runBlocking { LocalDataCleanup(drafts, operations).pendingWork(USER) }
        assertEquals(1, work.drafts)
    }
}

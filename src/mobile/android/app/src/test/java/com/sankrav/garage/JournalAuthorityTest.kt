package com.sankrav.garage

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.Submission
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException
import java.time.Instant

/**
 * Only an authoritative answer about the original operation may remove its record (C# JobsController.OpenJob and
 * JobPersistence.OpenJobAsync). Failures before the handler or in transport prove nothing about an earlier attempt.
 */
internal class JournalAuthorityTest {
    private val scope = MemberScope(USER, WORKSHOP_A, MEMBER_A)
    private val operations = FakeOperationDao()
    private val drafts = FakeDraftDao()
    private val later = Instant.parse("2030-01-01T00:00:00Z")

    private fun journal() = OperationJournal(operations, drafts, XorCipher(), FakeTransactor())

    private fun send(
        id: String,
        failure: Exception,
    ): Submission<String> =
        runBlocking {
            journal().submit(scope, NewOperation(id, CommandType.OpenJob, null, "{\"requestKey\":\"$id\"}"), { throw failure }, { true })
        }

    private fun api(
        status: Int,
        code: String? = null,
    ) = ApiFailure(status, code, retryAt = later)

    @Test
    fun retryAfterAnUncertainAttemptKeepsTheRecordUnlessTheAnswerIsAuthoritative() {
        val kept =
            listOf(
                api(429, "RateLimit.Exceeded"),
                api(503, "RateLimit.Unavailable"),
                api(503),
                api(500, "Internal.Unexpected"),
                api(400, "Validation.Failed"),
                api(401, "Auth.Unauthorized"),
                api(403, "Auth.Forbidden"),
                api(404, "Job.NotFound"),
                api(408),
                api(425),
                api(409, "Concurrency.Conflict"),
            )
        kept.forEachIndexed { index, failure ->
            val id = "kept-$index"
            send(id, NetworkFailure(IOException("lost")))
            val result = send(id, failure)
            assertEquals("$index", later, (result as Submission.Uncertain).retryAt)
            assertEquals("$index", OperationState.Uncertain, runBlocking { journal().find(scope, id) }?.state)
        }
        val authoritative = listOf("Customer.NotFound", "Vehicle.NotFound", "Job.AssigneeNotFound", "Job.VehicleNotOwnedByCustomer")
        authoritative.forEach { code ->
            send(code, NetworkFailure(IOException("lost")))
            assertTrue(code, send(code, api(if (code.endsWith("Customer")) 400 else 404, code)) is Submission.Rejected)
            assertNull(code, runBlocking { journal().find(scope, code) })
        }
    }

    @Test
    fun firstAttemptRemovesTheRecordOnlyWhenNothingCanHaveCommitted() {
        val removed = listOf(api(429, "RateLimit.Exceeded"), api(503, "RateLimit.Unavailable"), api(400, "Validation.Failed"), api(401))
        removed.forEachIndexed { index, failure ->
            assertTrue("$index", send("gone-$index", failure) is Submission.Rejected)
            assertNull("$index", runBlocking { journal().find(scope, "gone-$index") })
        }
        val kept = listOf(api(503), api(502), api(408), api(425))
        kept.forEachIndexed { index, failure ->
            assertTrue("$index", send("kept-$index", failure) !is Submission.Rejected)
            assertEquals("$index", OperationState.Uncertain, runBlocking { journal().find(scope, "kept-$index") }?.state)
        }
    }
}

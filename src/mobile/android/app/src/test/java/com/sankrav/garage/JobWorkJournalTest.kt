package com.sankrav.garage

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.Submission
import com.sankrav.garage.core.storage.PayloadCipher
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.features.work.WorkHost
import com.sankrav.garage.features.work.WorkModel
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal class JobWorkJournalTest {
    private val scope = MemberScope(USER, WORKSHOP_A, MEMBER_A)
    private val operations = FakeOperationDao()
    private val journal = OperationJournal(operations, FakeDraftDao(), XorCipher(), FakeTransactor())

    private suspend fun freeze(
        type: CommandType,
        id: String,
    ) {
        val saved = NewOperation(id, type, JOB_ID, """{"requestKey":"$id"}""")
        val result = journal.submit<String>(scope, saved, { throw ProtocolFailure() }, { true })
        assertTrue(result is Submission.Uncertain)
    }

    @Test
    fun authoritativeWorkRejectionsRetirePreviouslyUncertainSubmissions() {
        val failures =
            mapOf(
                CommandType.Estimate to listOf("Job.Closed", "Job.NotFound", "Estimate.NoPricedLines"),
                CommandType.Completion to
                    listOf("Job.Closed", "Job.NotFound", "Completion.DifferenceReasonRequired", "Completion.InvalidBillNumber"),
                CommandType.WorkEntry to listOf("Work.InvalidEntry", "Work.NegativeTotal"),
            )
        runBlocking {
            failures.forEach { (type, codes) ->
                codes.forEach { code ->
                    freeze(type, code)
                    val status = mapOf("Job.Closed" to 409, "Job.NotFound" to 404)[code] ?: 400
                    val failure = ApiFailure(status, code)
                    val result = journal.retry<String>(scope, code, { throw failure }, { true })
                    assertTrue(code, result is Submission.Rejected)
                    assertNull(code, journal.find(scope, code))
                }
            }
        }
    }

    @Test
    fun unreadableRequestCannotBeSentButCanBeExplicitlyForgotten() {
        val cipher =
            object : PayloadCipher by XorCipher() {
                override fun open(
                    sealed: ByteArray,
                    associated: ByteArray,
                ): ByteArray = throw StorageFailure()
            }
        val unreadable = OperationJournal(operations, FakeDraftDao(), cipher, FakeTransactor())
        runBlocking { freeze(CommandType.Completion, "saved") }
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/work" -> json(200, workJson())
                "GET /api/favourites" -> json(200, "[]")
                else -> null
            }
        }.use { h ->
            val api = GarageApi(h.server.url("/api/").toString(), "test")
            val model = WorkModel(api, h.session, unreadable)
            val host = WorkHost({}, {}, {})
            h.act { model.bind(h.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(2)), host) }
            h.waitFor { !model.state.busy }
            val pending = model.state.pending.single()
            assertFalse(pending.readable)
            assertFalse(model.state.stale)
            assertEquals("", pending.body)
            h.act {
                model.retry(pending.id)
                model.edit(ForgetDraft(pending.id))
                model.save("en")
            }
            h.waitFor { !model.state.busy }
            assertTrue(h.requests("/api/jobs/$JOB_ID/completion").isEmpty())
            assertTrue(model.state.writeable)
            assertTrue(operations.rows.isEmpty())
        }
    }
}

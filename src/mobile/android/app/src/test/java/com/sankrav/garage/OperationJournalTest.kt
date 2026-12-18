package com.sankrav.garage

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.IntakeOutcome
import com.sankrav.garage.core.db.IntakeSubmitter
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.SocketEffect
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean

internal class OperationJournalTest {
    /** A Garage stand-in that commits each request key once and replays it afterwards. */
    private class Fixture {
        val committed = ConcurrentHashMap<String, String>()
        val dropNextReply = AtomicBoolean()
        val routes =
            PathRoutes { request ->
                if (route(request) != "POST /api/jobs") return@PathRoutes null
                val body = request.body!!.utf8()
                val key =
                    garageJson
                        .parseToJsonElement(body)
                        .jsonObject
                        .getValue("requestKey")
                        .jsonPrimitive.content
                val previous = committed.putIfAbsent(key, body)
                when {
                    previous != null && previous != body -> json(409, """{"status":409,"code":"Job.RequestKeyReused"}""")
                    dropNextReply.getAndSet(false) -> MockResponse.Builder().onResponseStart(SocketEffect.ShutdownConnection).build()
                    else -> json(if (previous == null) 201 else 200, GarageApiTest.JOB)
                }
            }
        val server = MockWebServer()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val operations = FakeOperationDao()
        val drafts = FakeDraftDao()
        val transactor = FakeTransactor()
        lateinit var session: SessionCoordinator
        lateinit var jobs: JobRepository

        suspend fun start(): Workspace {
            server.dispatcher = routes
            server.start()
            val api = GarageApi(server.url("/api/").toString(), "test")
            session = SessionCoordinator(api, FakeSecretStore(), scope)
            session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), remember = false)
            jobs = JobRepository(api, session)
            return (session.state.value as SessionState.Active).workspace
        }

        /** A fresh process over the same database: new journal, recovery first. */
        suspend fun restart(): IntakeSubmitter {
            journal().recoverInterrupted()
            return IntakeSubmitter(jobs, journal())
        }

        fun journal() = OperationJournal(operations, drafts, XorCipher(), transactor)

        fun store() = IntakeDraftStore(drafts, operations)

        suspend fun draft(workspace: Workspace): IntakeDraft {
            val store = store()
            val draft =
                store
                    .open(
                        workspace.scope,
                    ).copy(customerId = "c1", vehicleId = "v1", complaint = " Brakes squeal ", estimate = "1250")
            assertTrue(store.save(draft))
            return store.load(workspace.scope)!!
        }

        fun close() {
            scope.cancel()
            server.close()
        }
    }

    private fun fixtureTest(block: suspend (Fixture, Workspace) -> Unit) =
        runTest {
            val fixture = Fixture()
            try {
                block(fixture, fixture.start())
            } finally {
                fixture.close()
            }
        }

    @Test
    fun crashBeforeSendIsRecoveredAndSentOnce() =
        fixtureTest { fixture, workspace ->
            val draft = fixture.draft(workspace)
            val body = JobRepository.freeze(draft.toOpenJobRequest()!!)
            try {
                fixture.journal().submit(
                    workspace.scope,
                    com.sankrav.garage.core.db
                        .NewOperation(draft.requestKey, com.sankrav.garage.core.db.CommandType.OpenJob, null, body),
                    send = { throw SimulatedCrash() },
                    accept = { true },
                )
                fail("Expected the simulated crash")
            } catch (_: SimulatedCrash) {
                // The process died after recording and before sending.
            }
            val stored =
                fixture.operations.rows.values
                    .single()
            assertFalse(stored.payload.decodeToString().contains("Brakes"))
            val submitter = fixture.restart()
            assertEquals(OperationState.Uncertain, fixture.journal().find(workspace.scope, draft.requestKey)!!.state)
            assertFalse(fixture.store().save(draft.copy(complaint = "Changed")))
            assertNull(fixture.store().startOver(workspace.scope))
            val outcome = submitter.submit(workspace, draft.copy(complaint = "Changed")) as IntakeOutcome.Opened
            assertFalse(outcome.replayed)
            assertEquals(listOf(body), fixture.routes.requests.map { it.body!!.utf8() })
            assertTrue(fixture.operations.rows.isEmpty())
            assertNull(fixture.store().load(workspace.scope))
        }

    @Test
    fun wakesUploadsOnlyAfterTheConfirmedDraftIsRetired() =
        fixtureTest { fixture, workspace ->
            val draft = fixture.draft(workspace)
            val calls = mutableListOf<String>()
            val submitter =
                IntakeSubmitter(
                    fixture.jobs,
                    fixture.journal(),
                    attachPhotos = { current, job ->
                        assertEquals(draft.photoTarget, current.photoTarget)
                        calls += job
                        1
                    },
                    wakeOutbox = {
                        assertNull(fixture.store().load(workspace.scope))
                        calls += "wake"
                    },
                )
            fixture.dropNextReply.set(true)
            assertEquals(IntakeOutcome.Uncertain(), submitter.submit(workspace, draft))
            assertTrue(calls.isEmpty())
            assertTrue(submitter.submit(workspace, draft) is IntakeOutcome.Opened)
            assertEquals(listOf("j1", "wake"), calls)
        }

    @Test
    fun lostReplyAfterCommitReplaysToOneJob() =
        fixtureTest { fixture, workspace ->
            val draft = fixture.draft(workspace)
            fixture.dropNextReply.set(true)
            assertEquals(IntakeOutcome.Uncertain(), IntakeSubmitter(fixture.jobs, fixture.journal()).submit(workspace, draft))
            assertEquals(1, fixture.committed.size)
            assertTrue(fixture.store().isFrozen(draft))
            val outcome = fixture.restart().submit(workspace, draft) as IntakeOutcome.Opened
            assertTrue(outcome.replayed)
            assertEquals("j1", outcome.job.id)
            assertEquals(1, fixture.committed.size)
            val bodies =
                fixture.routes.requests
                    .map { it.body!!.utf8() }
                    .distinct()
            assertEquals(1, bodies.size)
            assertTrue(fixture.operations.rows.isEmpty())
            assertNull(fixture.store().load(workspace.scope))
            assertFalse(fixture.store().save(draft.copy(complaint = "Late autosave")))
            assertNull(fixture.store().load(workspace.scope))
        }

    @Test
    fun crashAfterValidationRetiresOnReplay() =
        fixtureTest { fixture, workspace ->
            val draft = fixture.draft(workspace)
            fixture.transactor.crashes = true
            try {
                IntakeSubmitter(fixture.jobs, fixture.journal()).submit(workspace, draft)
                fail("Expected the simulated crash")
            } catch (_: SimulatedCrash) {
                // The reply was validated but the process died before the draft and record were retired.
            }
            fixture.transactor.crashes = false
            assertTrue(fixture.store().isFrozen(draft))
            val outcome = fixture.restart().submit(workspace, draft) as IntakeOutcome.Opened
            assertTrue(outcome.replayed)
            assertEquals(1, fixture.committed.size)
            assertTrue(fixture.operations.rows.isEmpty())
            assertNull(fixture.store().load(workspace.scope))
        }

    @Test
    fun reusedKeyIsKeptForReview() =
        fixtureTest { fixture, workspace ->
            val draft = fixture.draft(workspace)
            fixture.committed[draft.requestKey] = "{}"
            val outcome = IntakeSubmitter(fixture.jobs, fixture.journal()).submit(workspace, draft) as IntakeOutcome.Rejected
            assertTrue(outcome.keyReused)
            assertEquals("Job.RequestKeyReused", outcome.failure.code)
            assertEquals(OperationState.Rejected, fixture.journal().find(workspace.scope, draft.requestKey)!!.state)
            assertTrue(fixture.store().isFrozen(draft))
        }
}

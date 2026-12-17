package com.sankrav.garage

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobAssigneeDto
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.RememberedSession
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionEnded
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancel
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import mockwebserver3.SocketEffect
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

internal class SessionCoordinatorTest {
    private class Harness(
        handler: (RecordedRequest) -> MockResponse?,
    ) {
        val server = MockWebServer()
        val routes = PathRoutes(handler)
        val store = FakeSecretStore()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val cleared = mutableListOf<String>()
        val left = mutableListOf<Workspace>()
        lateinit var api: GarageApi

        fun start(): Harness {
            server.dispatcher = routes
            server.start()
            api = GarageApi(server.url("/api/").toString(), "test")
            return this
        }

        fun coordinator(store: FakeSecretStore = this.store) =
            SessionCoordinator(api, store, scope).apply {
                register(
                    object : SessionParticipant {
                        override suspend fun clearAccount(userId: String) {
                            cleared += userId
                        }

                        override suspend fun leaveWorkspace(workspace: Workspace) {
                            left += workspace
                        }
                    },
                )
            }

        fun close() {
            scope.cancel()
            server.close()
        }
    }

    private fun session(
        access: String,
        refresh: String,
        id: String,
    ) = garageJson.decodeFromString<AuthSessionResponse>(sessionJson(access, refresh, id))

    private fun active(coordinator: SessionCoordinator) = (coordinator.state.value as SessionState.Active).workspace

    private suspend fun assignees(
        harness: Harness,
        coordinator: SessionCoordinator,
        epoch: Long,
    ) = coordinator.read(epoch) { token -> harness.api.get<List<JobAssigneeDto>>("jobs/assignees", token) }

    private fun harness(handler: (RecordedRequest) -> MockResponse?) = Harness(handler).start()

    @Test
    fun twoSimultaneousUnauthorizedReadsConsumeOneRefreshToken() =
        runTest {
            val refreshes = AtomicInteger()
            val harness =
                harness { request ->
                    when (route(request)) {
                        "GET /api/jobs/assignees" -> {
                            if (request.headers["Authorization"] == "Bearer a2") json(200, "[]") else json(401, "{}")
                        }

                        "POST /api/auth/refresh" -> {
                            refreshes.incrementAndGet()
                            json(200, sessionJson("a2", "r2", "s2"))
                        }

                        else -> {
                            null
                        }
                    }
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                val epoch = active(coordinator).epoch
                val results = List(2) { async(Dispatchers.IO) { assignees(harness, coordinator, epoch) } }.awaitAll()
                assertEquals(listOf(emptyList<JobAssigneeDto>(), emptyList()), results)
                assertEquals(1, refreshes.get())
                assertTrue(
                    harness.routes.requests
                        .single { route(it) == "POST /api/auth/refresh" }
                        .body!!
                        .utf8()
                        .contains("\"r1\""),
                )
                assertTrue(
                    harness.store.values
                        .getValue(RememberedSession.CREDENTIAL)
                        .contains("r2"),
                )
            } finally {
                harness.close()
            }
        }

    @Test
    fun expiredSessionLeavesItsWorkspaceSoScheduledWorkIsCancelled() =
        runTest {
            val harness =
                harness { request ->
                    when (route(request)) {
                        "GET /api/jobs/assignees" -> json(401, "{}")
                        "POST /api/auth/refresh" -> json(401, """{"code":"Auth.RefreshTokenInvalid"}""")
                        else -> null
                    }
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                val workspace = active(coordinator)
                val failure = runCatching { assignees(harness, coordinator, workspace.epoch) }.exceptionOrNull()
                assertTrue(failure != null)
                assertTrue(coordinator.state.value is SessionState.SignedOut)
                assertEquals(listOf(workspace), harness.left)
            } finally {
                harness.close()
            }
        }

    @Test
    fun staleEpochResponseIsDropped() =
        runTest {
            val received = CompletableDeferred<Unit>()
            val release = CountDownLatch(1)
            val harness =
                harness { request ->
                    when (route(request)) {
                        "GET /api/jobs/assignees" -> {
                            received.complete(Unit)
                            release.await(5, TimeUnit.SECONDS)
                            json(200, "[]")
                        }

                        "POST /api/auth/refresh" -> {
                            json(200, sessionJson("a2", "r2", "s2", workshopJson(WORKSHOP_B, MEMBER_B)))
                        }

                        else -> {
                            null
                        }
                    }
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = false)
                val old = active(coordinator)
                val late = async(Dispatchers.IO) { runCatching { assignees(harness, coordinator, old.epoch) } }
                received.await()
                coordinator.selectWorkshop(WORKSHOP_B)
                release.countDown()
                assertTrue(late.await().exceptionOrNull() is StaleScope)
                assertEquals(WORKSHOP_B, active(coordinator).workshop.workshopId)
                assertTrue(harness.routes.requests.any { it.body?.utf8()?.contains(WORKSHOP_B) == true })
            } finally {
                harness.close()
            }
        }

    @Test
    fun uncheckedSessionWritesNothingToDisk() =
        runTest {
            val harness =
                harness { request ->
                    when (route(request)) {
                        "GET /api/jobs/assignees" -> {
                            if (request.headers["Authorization"] == "Bearer a2") json(200, "[]") else json(401, "{}")
                        }

                        "POST /api/auth/refresh" -> {
                            json(200, sessionJson("a2", "r2", "s2"))
                        }

                        else -> {
                            null
                        }
                    }
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = false)
                assignees(harness, coordinator, active(coordinator).epoch)
                assertTrue(harness.store.writes.all { it.second.isEmpty() })
                assertTrue(harness.store.values.isEmpty())
                // A new process with the same storage finds nothing to restore.
                val restarted = harness.coordinator()
                restarted.restore()
                assertEquals(SessionState.SignedOut(), restarted.state.value)
            } finally {
                harness.close()
            }
        }

    @Test
    fun lostRotationReplyForcesSignIn() =
        runTest {
            val pendingDuringSend = CompletableDeferred<String?>()
            lateinit var store: FakeSecretStore
            val harness =
                harness { request ->
                    when (route(request)) {
                        "GET /api/jobs/assignees" -> {
                            json(401, "{}")
                        }

                        "POST /api/auth/refresh" -> {
                            pendingDuringSend.complete(store.values[RememberedSession.CREDENTIAL])
                            MockResponse.Builder().onResponseStart(SocketEffect.ShutdownConnection).build()
                        }

                        else -> {
                            null
                        }
                    }
                }
            store = harness.store
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                try {
                    assignees(harness, coordinator, active(coordinator).epoch)
                    fail("Expected the session to end")
                } catch (_: SessionEnded) {
                    // Expected: the successor may exist on the server, so the old token cannot be trusted.
                }
                assertTrue(pendingDuringSend.await()!!.contains("\"pending\":true"))
                assertEquals(SessionState.SignedOut(SignedOutReason.Uncertain), coordinator.state.value)
                assertTrue(harness.store.values.isEmpty())
            } finally {
                harness.close()
            }
        }

    @Test
    fun failedSecureDeletionLeadsToLogoutIncompleteAndRecovery() =
        runTest {
            val harness = harness { request -> if (route(request) == "POST /api/auth/sign-out") empty(204) else null }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                harness.store.failDeletes = true
                coordinator.signOut()
                assertEquals(SessionState.Locked(LockReason.LogoutIncomplete), coordinator.state.value)
                assertEquals(USER, harness.store.values[RememberedSession.LOGOUT])
                // The process dies; the next launch resumes cleanup before anything else.
                harness.store.failDeletes = false
                val restarted = harness.coordinator()
                restarted.restore()
                assertEquals(SessionState.SignedOut(), restarted.state.value)
                assertTrue(harness.store.values.isEmpty())
                assertEquals(listOf(USER, USER), harness.cleared)
                withContext(Dispatchers.IO) { harness.server.takeRequest(5, TimeUnit.SECONDS) }
                val revoke = harness.routes.requests.single { route(it) == "POST /api/auth/sign-out" }
                assertEquals("Bearer a1", revoke.headers["Authorization"])
                assertTrue(revoke.body!!.utf8().contains("r1"))
            } finally {
                harness.close()
            }
        }

    @Test
    fun switchDeniedRequiresSignIn() =
        runTest {
            val harness =
                harness { request ->
                    when (route(request)) {
                        "POST /api/auth/refresh" -> json(403, """{"status":403,"code":"Auth.Forbidden"}""")
                        "POST /api/auth/sign-out" -> empty(204)
                        else -> null
                    }
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                val old = active(coordinator)
                coordinator.selectWorkshop(WORKSHOP_B)
                assertEquals(SessionState.SignedOut(SignedOutReason.SwitchDenied), coordinator.state.value)
                assertTrue(harness.store.values.isEmpty())
                try {
                    assignees(harness, coordinator, old.epoch)
                    fail("Expected the old workspace to be closed")
                } catch (_: StaleScope) {
                    // Expected: nothing from the old workspace can run after a denied switch.
                }
            } finally {
                harness.close()
            }
        }

    @Test
    fun switchTheServerNeverProcessedKeepsTheCurrentWorkshop() =
        runTest {
            val harness =
                harness { request ->
                    if (route(request) == "POST /api/auth/refresh") json(503, "{}") else null
                }
            try {
                val coordinator = harness.coordinator()
                coordinator.install(session("a1", "r1", "s1"), remember = true)
                val before = active(coordinator)
                try {
                    coordinator.selectWorkshop(WORKSHOP_B)
                    fail("Expected the failure to surface")
                } catch (failure: ApiFailure) {
                    assertEquals(503, failure.status)
                }
                val after = active(coordinator)
                assertEquals(before.workshop, after.workshop)
                assertTrue(after.epoch > before.epoch)
                assertTrue(coordinator.remembered)
                assertTrue(harness.cleared.isEmpty())
            } finally {
                harness.close()
            }
        }

    @Test
    fun restoreRotatesRememberedTokenAndVerifiesIdentity() =
        runTest {
            val harness =
                harness { request ->
                    when (route(request)) {
                        "POST /api/auth/refresh" -> {
                            json(200, sessionJson("a2", "r2", "s2"))
                        }

                        "GET /api/auth/me" -> {
                            val body = sessionJson("a2", "r2", "s2")
                            val me = garageJson.parseToJsonElement(body).toString()
                            json(200, me)
                        }

                        else -> {
                            null
                        }
                    }
                }
            try {
                harness.coordinator().install(session("a1", "r1", "s1"), remember = true)
                val restarted = harness.coordinator()
                restarted.restore()
                val workspace = active(restarted)
                assertEquals(MEMBER_A, workspace.memberId)
                assertTrue(
                    harness.store.values
                        .getValue(RememberedSession.CREDENTIAL)
                        .contains("r2"),
                )
                assertEquals(
                    "Bearer a2",
                    harness.routes.requests
                        .single { route(it) == "GET /api/auth/me" }
                        .headers["Authorization"],
                )
            } finally {
                harness.close()
            }
        }
}

package com.sankrav.garage

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobAssigneeDto
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.RememberedSession
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/** Coordinator operations must finish and publish a state whoever cancels the caller (SPEC 3.2). */
internal class SessionResilienceTest {
    private class Rig : AutoCloseable {
        val refreshes = AtomicInteger()
        val refreshSeen = CompletableDeferred<Unit>()
        val release = CountDownLatch(1)
        val store = FakeSecretStore()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val server = MockWebServer()
        val routes = PathRoutes(::respond)
        val api: GarageApi
        val coordinator: SessionCoordinator

        @Volatile
        var target = workshopJson(WORKSHOP_A, MEMBER_A)

        init {
            server.dispatcher = routes
            server.start()
            api = GarageApi(server.url("/api/").toString(), "test")
            coordinator = SessionCoordinator(api, store, scope)
        }

        private fun respond(request: RecordedRequest): MockResponse? =
            when (route(request)) {
                "GET /api/jobs/assignees" -> {
                    if (request.headers["Authorization"] == "Bearer a2") json(200, "[]") else json(401, "{}")
                }

                "GET /api/auth/me" -> {
                    json(200, sessionJson("a2", "r2", "s2"))
                }

                "POST /api/auth/sign-out" -> {
                    empty(204)
                }

                "POST /api/auth/refresh" -> {
                    refreshes.incrementAndGet()
                    refreshSeen.complete(Unit)
                    release.await(5, TimeUnit.SECONDS)
                    json(200, sessionJson("a2", "r2", "s2", target))
                }

                else -> {
                    null
                }
            }

        suspend fun install(remember: Boolean = true) =
            coordinator.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), remember)

        fun epoch() = (coordinator.state.value as SessionState.Active).workspace.epoch

        suspend fun assignees(epoch: Long) = coordinator.read(epoch) { api.get<List<JobAssigneeDto>>("jobs/assignees", it) }

        suspend fun awaitState(predicate: (SessionState) -> Boolean) = withTimeout(5_000) { coordinator.state.first(predicate) }

        /** Starts [block] on another coroutine, cancels it once the refresh reached the server, then lets the reply through. */
        suspend fun cancelDuringRefresh(block: suspend () -> Unit) {
            val caller = scope.launch { block() }
            withTimeout(5_000) { refreshSeen.await() }
            caller.cancelAndJoin()
            release.countDown()
        }

        override fun close() {
            release.countDown()
            scope.cancel()
            server.close()
        }
    }

    private fun rigTest(block: suspend (Rig) -> Unit) = runBlocking { Rig().use { block(it) } }

    @Test
    fun cancelledReadStillAdoptsTheRotation() =
        rigTest { rig ->
            rig.install()
            val epoch = rig.epoch()
            rig.cancelDuringRefresh { rig.assignees(epoch) }
            assertEquals(emptyList<JobAssigneeDto>(), withTimeout(5_000) { rig.assignees(rig.epoch()) })
            assertEquals(1, rig.refreshes.get())
            assertTrue(
                rig.store.values
                    .getValue(RememberedSession.CREDENTIAL)
                    .contains("r2"),
            )
        }

    @Test
    fun cancelledSwitchStillPublishesTheNewWorkspace() =
        rigTest { rig ->
            rig.install()
            rig.target = workshopJson(WORKSHOP_B, MEMBER_B)
            rig.cancelDuringRefresh { rig.coordinator.selectWorkshop(WORKSHOP_B) }
            val active = rig.awaitState { it is SessionState.Active } as SessionState.Active
            assertEquals(WORKSHOP_B, active.workspace.workshop.workshopId)
        }

    @Test
    fun cancelledRestoreStillPublishesASession() =
        rigTest { rig ->
            rig.install()
            val restarted = SessionCoordinator(rig.api, rig.store, rig.scope)
            val caller = rig.scope.launch { restarted.restore() }
            withTimeout(5_000) { rig.refreshSeen.await() }
            caller.cancelAndJoin()
            rig.release.countDown()
            withTimeout(5_000) { restarted.state.first { it is SessionState.Active } }
            assertEquals(1, rig.refreshes.get())
        }

    @Test
    fun cancelledSignOutStillFinishesCleanup() =
        rigTest { rig ->
            val entered = CompletableDeferred<Unit>()
            val gate = CompletableDeferred<Unit>()
            rig.coordinator.register(
                object : SessionParticipant {
                    override suspend fun clearAccount(userId: String) {
                        entered.complete(Unit)
                        gate.await()
                    }
                },
            )
            rig.install()
            val caller = rig.scope.launch { rig.coordinator.signOut() }
            withTimeout(5_000) { entered.await() }
            caller.cancelAndJoin()
            gate.complete(Unit)
            assertEquals(SessionState.SignedOut(), rig.awaitState { it is SessionState.SignedOut })
            assertTrue(rig.store.values.isEmpty())
        }

    @Test
    fun storageFailureDuringRefreshIsAGarageFailureAndKeepsTheSession() =
        rigTest { rig ->
            rig.install()
            rig.release.countDown()
            val epoch = rig.epoch()
            rig.store.failWrites = true
            try {
                rig.assignees(epoch)
                fail("Expected the refresh to fail before sending")
            } catch (failure: GarageFailure) {
                assertTrue(failure.message!!.isNotEmpty())
            }
            assertEquals(0, rig.refreshes.get())
            assertEquals(epoch, rig.epoch())
            rig.store.failWrites = false
            assertEquals(emptyList<JobAssigneeDto>(), rig.assignees(epoch))
            assertEquals(1, rig.refreshes.get())
        }
}

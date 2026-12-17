package com.sankrav.garage

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobAssigneeDto
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.RememberedSession
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.SignedOutReason
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/** Restore stays locked until GET auth/me verifies the successor, and a successor that cannot be stored is never used. */
internal class SessionVerificationTest {
    private class Rig : AutoCloseable {
        val store = FakeSecretStore()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val server = MockWebServer()
        val refreshes = AtomicInteger()
        val me = ConcurrentHashMap<String, () -> MockResponse>()
        val routes =
            PathRoutes { request ->
                when (route(request)) {
                    "POST /api/auth/refresh" -> {
                        val n = refreshes.incrementAndGet() + 1
                        val switching = request.body!!.utf8().contains(WORKSHOP_B)
                        val target = if (switching) workshopJson(WORKSHOP_B, MEMBER_B) else workshopJson(WORKSHOP_A, MEMBER_A)
                        json(200, sessionJson("a$n", "r$n", "s$n", target))
                    }

                    "GET /api/auth/me" -> {
                        me["reply"]?.invoke()
                            ?: json(200, sessionJson("x", "x", "x", workshopJson(WORKSHOP_A, MEMBER_A, "Manager"), role = "Manager"))
                    }

                    "GET /api/jobs/assignees" -> {
                        if (request.headers["Authorization"] == "Bearer a1") json(401, "{}") else json(200, "[]")
                    }

                    "POST /api/auth/sign-out" -> {
                        empty(204)
                    }

                    else -> {
                        null
                    }
                }
            }
        val api: GarageApi

        init {
            server.dispatcher = routes
            server.start()
            api = GarageApi(server.url("/api/").toString(), "test")
        }

        fun coordinator() = SessionCoordinator(api, store, scope)

        suspend fun installed(remember: Boolean = true) =
            coordinator().apply {
                install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), remember)
            }

        fun revoked() = routes.requests.filter { route(it) == "POST /api/auth/sign-out" }.map { it.body!!.utf8() }

        override fun close() {
            scope.cancel()
            server.close()
        }
    }

    private fun rigTest(block: suspend (Rig) -> Unit) = runBlocking { Rig().use { block(it) } }

    @Test
    fun temporaryVerificationFailureStaysLockedAndRetriesOnlyTheCheck() =
        rigTest { rig ->
            rig.installed()
            rig.me["reply"] = { json(503, """{"code":"Internal.Unexpected"}""").newBuilder().addHeader("Retry-After", "7").build() }
            val restarted = rig.coordinator()
            restarted.restore()
            val locked = restarted.state.value as SessionState.Locked
            assertEquals(LockReason.Unavailable, locked.reason)
            assertTrue(locked.retryAt != null)
            assertEquals(1, rig.refreshes.get())
            rig.me.clear()
            restarted.retry()
            val active = restarted.state.value as SessionState.Active
            assertEquals(1, rig.refreshes.get())
            assertEquals(WorkshopRole.Manager, active.workspace.role)
        }

    @Test
    fun storedSuccessorStillWorksAfterProcessDeathDuringVerification() =
        rigTest { rig ->
            rig.installed()
            rig.me["reply"] = {
                MockResponse
                    .Builder()
                    .code(200)
                    .body("not json")
                    .build()
            }
            val first = rig.coordinator()
            first.restore()
            assertTrue(first.state.value is SessionState.Locked)
            rig.me.clear()
            val next = rig.coordinator()
            next.restore()
            assertTrue(next.state.value is SessionState.Active)
            assertTrue(
                rig.routes.requests
                    .last { route(it) == "POST /api/auth/refresh" }
                    .body!!
                    .utf8()
                    .contains("\"r2\""),
            )
        }

    @Test
    fun authorizationFailureOfTheCheckEndsTheSession() =
        rigTest { rig ->
            for (reply in listOf("""{"code":"Auth.Forbidden"}""" to 403, """{"code":"Auth.AccountInactive"}""" to 401)) {
                rig.installed()
                rig.me["reply"] = { json(reply.second, reply.first) }
                val restarted = rig.coordinator()
                restarted.restore()
                assertTrue(restarted.state.value is SessionState.SignedOut)
                assertTrue(rig.store.values.isEmpty())
            }
        }

    @Test
    fun successorThatCannotBeStoredIsNeverUsed() =
        rigTest { rig ->
            val coordinator = rig.installed()
            val epoch = (coordinator.state.value as SessionState.Active).workspace.epoch
            rig.store.failCommits = true
            try {
                coordinator.read(epoch) { rig.api.get<List<JobAssigneeDto>>("jobs/assignees", it) }
                fail("Expected the session to end")
            } catch (_: Exception) {
                // The successor could not be committed before use.
            }
            assertEquals(SessionState.SignedOut(SignedOutReason.NotSaved), coordinator.state.value)
            assertTrue(rig.store.values.isEmpty())
            awaitTrue { rig.revoked().any { it.contains("\"r2\"") } }
        }

    @Test
    fun restoreAndSwitchAlsoRefuseAnUnstoredSuccessor() =
        rigTest { rig ->
            rig.installed()
            rig.store.failCommits = true
            val restarted = rig.coordinator()
            restarted.restore()
            assertEquals(SessionState.SignedOut(SignedOutReason.NotSaved), restarted.state.value)
            rig.store.failCommits = false
            val switching = rig.installed()
            rig.store.failCommits = true
            try {
                switching.selectWorkshop(WORKSHOP_B)
            } catch (_: Exception) {
                // Either way the new workshop must not open.
            }
            assertEquals(SessionState.SignedOut(SignedOutReason.NotSaved), switching.state.value)
        }

    @Test
    fun memoryOnlySessionIsUnaffectedByStorage() =
        rigTest { rig ->
            val coordinator = rig.installed(remember = false)
            rig.store.failWrites = true
            val epoch = (coordinator.state.value as SessionState.Active).workspace.epoch
            assertEquals(emptyList<JobAssigneeDto>(), coordinator.read(epoch) { rig.api.get<List<JobAssigneeDto>>("jobs/assignees", it) })
            assertTrue(coordinator.state.value is SessionState.Active)
            assertTrue(rig.store.values[RememberedSession.CREDENTIAL] == null)
        }
}

package com.sankrav.garage

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.auth.Account
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.notifications.PushRegistration
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/** Sign-out never waits on Firebase, bindings follow the workspace, and FCM callbacks do not double-register. */
internal class PushLifecycleTest {
    private class Rig(
        val h: JobsHarness,
        val prefs: MapPreferences = MapPreferences(),
        val tokens: FakeTokens = FakeTokens(),
        val sink: FakeSink = FakeSink(),
        participant: Boolean = true,
    ) {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val push =
            PushRegistration(prefs, GarageApi(h.server.url("/api/").toString(), "test"), h.session, tokens, sink, scope)

        val binding get() = prefs.getString("binding", null)

        init {
            if (participant) h.session.register(push)
        }

        fun close() = scope.cancel()
    }

    private fun handler() =
        { request: RecordedRequest ->
            when (route(request)) {
                "POST /api/devices/push-token", "DELETE /api/devices/push-token" -> empty(204)
                "GET /api/alerts" -> json(200, alertsJson(ALERT_1 to false))
                else -> null
            }
        }

    private fun JobsHarness.posts() = requests("/api/devices/push-token").count { it.method == "POST" }

    @Test
    fun clearingTheAccountNeverWaitsForFirebaseToUnregister() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val stuck = CompletableDeferred<Unit>()
            rig.tokens.unregister = stuck
            runBlocking { withTimeout(FAST_MS) { rig.push.clearAccount(USER) } }
            assertNull(rig.binding)
            assertEquals(1, rig.tokens.forgotten)
            assertEquals(0, rig.tokens.deleted)
            stuck.complete(Unit)
            h.waitFor { rig.tokens.deleted == 1 }
            rig.close()
        }
    }

    @Test
    fun theTokenEchoedByRegistrationIsNotSentTwice() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.tokens.echo = { rig.push.tokenChanged(it) }
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.posts())
            rig.close()
        }
    }

    @Test
    fun anUnregisteredOldTokenKeepsTheCurrentOneAndTheCurrentOneRegistersAgain() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            rig.push.tokenRemoved("an-older-token")
            Thread.sleep(SETTLE_MS)
            assertTrue(rig.push.ready.value)
            assertEquals(1, h.posts())
            rig.tokens.token = "fcm-token-2"
            rig.push.tokenRemoved("fcm-token-1")
            h.waitFor { h.posts() == 2 && rig.push.ready.value }
            rig.close()
        }
    }

    @Test
    fun aNewSessionGetsAFreshBindingAndOnlyTheOutgoingOneIsRevoked() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val first = checkNotNull(rig.binding)
            // Without a workspace ending there is nothing to revoke, even though a binding is stored.
            runBlocking { rig.push.revokeRemote(outgoingOf("a1")) }
            assertTrue(h.requests("/api/devices/push-token").none { it.method == "DELETE" })
            // Signing in again replaces the session: the old one is revoked in the background with its own bearer.
            h.install("a2", "r2", "s2")
            h.waitFor { h.posts() == 2 && rig.push.ready.value }
            val second = checkNotNull(rig.binding)
            assertNotEquals(first, second)
            assertFalse(rig.push.matches(first, h.workspace))
            h.waitFor { h.requests("/api/devices/push-token").any { it.method == "DELETE" } }
            val removal = h.requests("/api/devices/push-token").single { it.method == "DELETE" }
            assertTrue(checkNotNull(removal.body).utf8().contains(first))
            assertFalse(checkNotNull(removal.body).utf8().contains(second))
            assertEquals("Bearer a1", removal.headers["Authorization"])
            assertEquals(second, rig.binding)
            rig.close()
        }
    }

    @Test
    fun theOwnerChangesWithMembershipAndRole() {
        val user = StaffUser("user-1", "Asha Patil", "asha@example.test", emailVerified = true)

        fun owner(
            role: WorkshopRole,
            member: String,
        ): String {
            val workshop = WorkshopSummary(WORKSHOP_A, "Shree Ganesh Motors", role, member)
            return PushRegistration.ownerOf(Workspace(Account(user, listOf(workshop)), workshop, 1))
        }
        assertEquals(owner(WorkshopRole.Adviser, "m1"), owner(WorkshopRole.Adviser, "m1"))
        assertNotEquals(owner(WorkshopRole.Adviser, "m1"), owner(WorkshopRole.Owner, "m1"))
        assertNotEquals(owner(WorkshopRole.Adviser, "m1"), owner(WorkshopRole.Adviser, "m2"))
    }

    @Test
    fun foregroundFollowsNotificationAccessChangedInSettings() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            rig.sink.enabled = false
            rig.push.foreground()
            assertFalse(rig.push.ready.value)
            assertFalse(rig.push.allowed.value)
            rig.sink.enabled = true
            rig.push.foreground()
            assertTrue(rig.push.allowed.value)
            h.waitFor { rig.push.ready.value }
            rig.close()
        }
    }

    @Test
    fun droppedMessagesAskForARefresh() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            val hint = rig.scope.async(start = CoroutineStart.UNDISPATCHED) { rig.push.hints.first() }
            rig.push.messagesDropped()
            runBlocking { withTimeout(FAST_MS) { hint.await() } }
            rig.close()
        }
    }

    @Test
    fun aRegistrationAfterSignOutWaitsForTheOldTokenToBeUnregistered() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val stuck = CompletableDeferred<Unit>()
            rig.tokens.unregister = stuck
            runBlocking { rig.push.clearAccount(USER) }
            // The next person signs in before Google Play services has answered.
            h.install("a2", "r2", "s2")
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.posts())
            stuck.complete(Unit)
            h.waitFor { h.posts() == 2 && rig.push.ready.value }
            assertEquals(1, rig.tokens.deleted)
            rig.close()
        }
    }

    @Test
    fun aRegistrationThatOutlivesItsWorkspaceCommitsNothing() {
        val gate = CountDownLatch(1)
        val posts = AtomicInteger()
        JobsHarness(
            handler = { request ->
                when (route(request)) {
                    "POST /api/devices/push-token" -> {
                        posts.incrementAndGet()
                        gate.await(5, TimeUnit.SECONDS)
                        empty(204)
                    }

                    else -> {
                        null
                    }
                }
            },
        ).use { h ->
            val rig = Rig(h, participant = false)
            rig.push.start()
            h.waitFor { posts.get() == 1 }
            runBlocking { rig.push.leaveWorkspace(h.workspace) }
            gate.countDown()
            Thread.sleep(SETTLE_MS)
            assertNull(rig.binding)
            assertFalse(rig.push.ready.value)
            rig.close()
        }
    }

    @Test
    fun aSessionThatEndsWithoutAWorkspaceStillDropsItsBindingAndNotifications() {
        JobsHarness(handler = handler()).use { h ->
            // Not a participant: like a remembered session that fails to restore, nothing calls leave or clear.
            val rig = Rig(h, participant = false)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            runBlocking { h.session.signOut() }
            h.waitFor { rig.binding == null }
            h.waitFor { rig.sink.cancelled >= 1 }
            assertFalse(rig.push.ready.value)
            rig.close()
        }
    }

    @Test
    fun aBindingMatchesOnlyTheWorkspaceItWasRegisteredFor() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val binding = checkNotNull(rig.binding)
            val workspace = h.workspace
            assertTrue(rig.push.matches(binding, workspace))
            val owner = workspace.workshop.copy(role = WorkshopRole.Owner)
            assertFalse(rig.push.matches(binding, workspace.copy(workshop = owner)))
            rig.close()
        }
    }

    @Test
    fun aRevocationDeletesOnlyItsOwnAccountsBindings() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h, participant = false)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val binding = checkNotNull(rig.binding)
            runBlocking {
                rig.push.leaveWorkspace(h.workspace)
                rig.push.revokeRemote(outgoingOf("other", userId = "22222222-2222-2222-2222-222222222222"))
            }
            assertTrue(h.requests("/api/devices/push-token").none { it.method == "DELETE" })
            runBlocking {
                rig.push.revokeRemote(outgoingOf("a1"))
                rig.push.revokeRemote(outgoingOf("a1"))
            }
            val removal = h.requests("/api/devices/push-token").single { it.method == "DELETE" }
            assertTrue(checkNotNull(removal.body).utf8().contains(binding))
            rig.close()
        }
    }

    private companion object {
        const val FAST_MS = 1_000L
        const val SETTLE_MS = 200L
    }
}

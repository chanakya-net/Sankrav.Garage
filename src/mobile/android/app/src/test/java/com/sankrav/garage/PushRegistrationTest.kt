package com.sankrav.garage

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.notifications.AlertTap
import com.sankrav.garage.core.notifications.PushRegistration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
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

internal class PushRegistrationTest {
    private class Rig(
        val h: JobsHarness,
        val prefs: MapPreferences = MapPreferences(),
        val tokens: FakeTokens = FakeTokens(),
        val sink: FakeSink = FakeSink(),
    ) {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val push =
            PushRegistration(prefs, GarageApi(h.server.url("/api/").toString(), "test"), h.session, tokens, sink, scope)

        val binding get() = prefs.getString("binding", null)

        fun close() = scope.cancel()
    }

    private fun handler(alerts: String = alertsJson(ALERT_1 to false)) =
        { request: RecordedRequest ->
            when (route(request)) {
                "POST /api/devices/push-token", "DELETE /api/devices/push-token" -> empty(204)
                "GET /api/alerts" -> json(200, alerts)
                else -> null
            }
        }

    @Test
    fun registersOnceAndKeepsTheBindingForTheSameOwner() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val first = checkNotNull(rig.binding)
            val body = checkNotNull(h.requests("/api/devices/push-token").single().body).utf8()
            assertTrue(body.contains("\"bindingId\":\"$first\""))
            assertTrue(body.contains("\"platform\":\"Android\""))
            assertTrue(body.contains("\"workshopId\":\"$WORKSHOP_A\""))
            rig.push.tokenChanged("fcm-token-1")
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.requests("/api/devices/push-token").size)
            rig.tokens.token = "fcm-token-2"
            rig.push.tokenChanged("fcm-token-2")
            h.waitFor { h.requests("/api/devices/push-token").size == 2 }
            assertEquals(first, rig.binding)
            rig.close()
        }
    }

    @Test
    fun aBindingOwnedBySomeoneElseIsReplaced() {
        JobsHarness(handler = handler()).use { h ->
            val prefs = MapPreferences()
            prefs.values["binding"] = STALE
            prefs.values["owner"] = "someone-else"
            val rig = Rig(h, prefs)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            assertNotEquals(STALE, rig.binding)
            assertFalse(rig.push.matches(STALE, h.workspace))
            rig.close()
        }
    }

    @Test
    fun withoutPermissionOrConfigurationNothingIsRegistered() {
        JobsHarness(handler = handler()).use { h ->
            val denied = Rig(h, sink = FakeSink(enabled = false))
            denied.push.start()
            val unconfigured = Rig(h, tokens = FakeTokens(configured = false))
            unconfigured.push.start()
            Thread.sleep(SETTLE_MS)
            assertFalse(denied.push.ready.value)
            assertFalse(unconfigured.push.ready.value)
            assertEquals(0, h.requests("/api/devices/push-token").size)
            denied.close()
            unconfigured.close()
        }
    }

    @Test
    fun aPushForAStaleBindingIsDroppedWithoutAnyRead() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            runBlocking { rig.push.deliver(AlertTap(STALE, ALERT_1)) }
            assertEquals(0, h.requests("/api/alerts").size)
            assertTrue(rig.sink.shown.isEmpty())
            rig.close()
        }
    }

    @Test
    fun onlyAnUnreadVisibleAlertIsShown() {
        JobsHarness(handler = handler(alertsJson(ALERT_1 to false, ALERT_2 to true))).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val binding = checkNotNull(rig.binding)
            runBlocking {
                rig.push.deliver(AlertTap(binding, ALERT_1))
                rig.push.deliver(AlertTap(binding, ALERT_2))
                rig.push.deliver(AlertTap(binding, "a3000000-0000-0000-0000-000000000003"))
            }
            assertEquals(listOf(AlertTap(binding, ALERT_1)), rig.sink.shown.toList())
            assertEquals(3, h.requests("/api/alerts").size)
            rig.close()
        }
    }

    @Test
    fun signOutRemovesTheBindingWithTheOutgoingBearerAndClearsTheDevice() {
        JobsHarness(handler = handler()).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val binding = checkNotNull(rig.binding)
            // The same order as sign-out: local cleanup first, then the remote delete with the outgoing bearer.
            runBlocking {
                rig.push.clearAccount(USER)
                rig.push.revokeRemote(outgoingOf("a1"))
            }
            val removal = h.requests("/api/devices/push-token").single { it.method == "DELETE" }
            assertTrue(checkNotNull(removal.body).utf8().contains(binding))
            assertEquals("Bearer a1", removal.headers["Authorization"])
            assertNull(rig.binding)
            assertFalse(rig.push.ready.value)
            assertEquals(1, rig.tokens.forgotten)
            h.waitFor { rig.tokens.deleted == 1 }
            assertEquals(1, rig.sink.cancelled)
            rig.close()
        }
    }

    @Test
    fun aWorkspaceChangeDuringRegistrationDoesNotStopLaterRegistrations() {
        val gate = CountDownLatch(1)
        val posts = AtomicInteger()
        JobsHarness(
            handler = { request ->
                when (route(request)) {
                    "POST /api/devices/push-token" -> {
                        if (posts.incrementAndGet() == 1) gate.await(5, TimeUnit.SECONDS)
                        empty(204)
                    }

                    else -> {
                        null
                    }
                }
            },
        ).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { posts.get() == 1 }
            h.install("a2", "r2", "s2")
            gate.countDown()
            h.waitFor { posts.get() == 2 && rig.push.ready.value }
            rig.close()
        }
    }

    @Test
    fun aWorkspaceChangeWhileAPushIsReadDropsItWithoutThrowing() {
        val gate = CountDownLatch(1)
        JobsHarness(
            handler = { request ->
                when (route(request)) {
                    "POST /api/devices/push-token" -> {
                        empty(204)
                    }

                    "GET /api/alerts" -> {
                        gate.await(5, TimeUnit.SECONDS)
                        json(200, alertsJson(ALERT_1 to false))
                    }

                    else -> {
                        null
                    }
                }
            },
        ).use { h ->
            val rig = Rig(h)
            rig.push.start()
            h.waitFor { rig.push.ready.value }
            val binding = checkNotNull(rig.binding)
            val delivery = rig.scope.async { rig.push.deliver(AlertTap(binding, ALERT_1)) }
            h.waitFor { h.requests("/api/alerts").size == 1 }
            h.install("a2", "r2", "s2")
            gate.countDown()
            runBlocking { delivery.await() }
            assertTrue(rig.sink.shown.isEmpty())
            rig.close()
        }
    }

    private companion object {
        const val STALE = "5ta1e000-0000-0000-0000-000000000000"
        const val SETTLE_MS = 200L
    }
}

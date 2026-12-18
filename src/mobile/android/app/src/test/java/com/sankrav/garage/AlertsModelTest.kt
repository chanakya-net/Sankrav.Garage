package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.alerts.StaffAlertDto
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.features.alerts.AlertsModel
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

internal class AlertsModelTest {
    private fun model(
        h: JobsHarness,
        push: MutableStateFlow<Boolean>,
        pollMs: Long = 60_000L,
    ): AlertsModel {
        val api = GarageApi(h.server.url("/api/").toString(), "test")
        return AlertsModel(AlertRepository(api, h.session), h.session, push, pollMs)
    }

    private fun JobsHarness.done(alerts: AlertsModel) =
        act {
            alerts.reset()
            alerts.viewModelScope.cancel()
        }

    @Test
    fun pollsOnlyWhilePushIsUnavailableAndStopsInTheBackground() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> json(200, alertsJson(ALERT_1 to false)).also { reads.incrementAndGet() }
                else -> null
            }
        }.use { h ->
            val push = MutableStateFlow(true)
            val alerts = model(h, push, pollMs = POLL_MS)
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 1 }
            Thread.sleep(POLL_MS * 4)
            assertEquals(1, reads.get())
            push.value = false
            h.waitFor { reads.get() >= 3 }
            h.act { alerts.background() }
            Thread.sleep(POLL_MS)
            val stopped = reads.get()
            Thread.sleep(POLL_MS * 4)
            assertEquals(stopped, reads.get())
            h.done(alerts)
        }
    }

    @Test
    fun overlappingRefreshesCoalesceIntoOneFollowUpRead() {
        val reads = AtomicInteger()
        val gate = CountDownLatch(1)
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> {
                    if (reads.incrementAndGet() == 1) gate.await(5, TimeUnit.SECONDS)
                    json(200, alertsJson(ALERT_1 to false))
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val alerts = model(h, MutableStateFlow(true))
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { reads.get() == 1 }
            h.act {
                alerts.refresh()
                alerts.refresh()
                alerts.refresh()
            }
            gate.countDown()
            h.waitFor { !alerts.state.loading && reads.get() == 2 }
            Thread.sleep(SETTLE_MS)
            assertEquals(2, reads.get())
            h.done(alerts)
        }
    }

    @Test
    fun openingAnUnreadAlertMarksItReadAndOpensItsJob() {
        val read = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> json(200, alertsJson(ALERT_1 to (read.get() > 0), ALERT_2 to true))
                "POST /api/alerts/$ALERT_1/read" -> empty(204).also { read.incrementAndGet() }
                else -> null
            }
        }.use { h ->
            val alerts = model(h, MutableStateFlow(true))
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 1 }
            val opened = mutableListOf<String>()
            h.act { alerts.open(checkNotNull(alerts.state.alerts).alerts.first()) { opened += it } }
            assertEquals(0, alerts.state.unread)
            assertEquals(listOf(JOB_ID), opened)
            h.waitFor { read.get() == 1 }
            h.act { alerts.open(checkNotNull(alerts.state.alerts).alerts.last()) { opened += it } }
            Thread.sleep(SETTLE_MS)
            assertTrue(h.requests("/api/alerts/$ALERT_2/read").isEmpty())
            assertEquals(2, opened.size)
            h.done(alerts)
        }
    }

    @Test
    fun aTapForAnAlertNoLongerVisibleOpensNothing() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> json(200, alertsJson(ALERT_2 to false))
                else -> null
            }
        }.use { h ->
            val alerts = model(h, MutableStateFlow(true))
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 1 }
            val routed = mutableListOf<StaffAlertDto?>()
            h.act { alerts.openFromPush(h.workspace, ALERT_1) { routed += it } }
            h.waitFor { routed.isNotEmpty() }
            assertEquals(listOf(null), routed)
            h.done(alerts)
        }
    }

    private companion object {
        const val POLL_MS = 60L
        const val SETTLE_MS = 150L
    }
}

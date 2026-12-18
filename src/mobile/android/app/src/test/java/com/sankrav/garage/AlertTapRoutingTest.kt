package com.sankrav.garage

import android.content.Intent
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.alerts.StaffAlertDto
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.notifications.AlertNotifier
import com.sankrav.garage.core.notifications.AlertTap
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.features.alerts.AlertTaps
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.jobs.DetailState
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsState
import com.sankrav.garage.features.jobs.Load
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/** A notification tap: kept across recreation, validated by a fresh read, and never discarding unsaved work. */
internal class AlertTapRoutingTest {
    private val tap = AlertTap(BINDING, ALERT_1)

    private fun model(h: JobsHarness): AlertsModel {
        val api = GarageApi(h.server.url("/api/").toString(), "test")
        return AlertsModel(AlertRepository(api, h.session), h.session, MutableStateFlow(true))
    }

    private fun JobsHarness.done(alerts: AlertsModel) =
        act {
            alerts.reset()
            alerts.viewModelScope.cancel()
        }

    private fun cooldown(seconds: Int): MockResponse =
        json(429, """{"status":429,"code":"RateLimit.Exceeded"}""").newBuilder().addHeader("Retry-After", seconds.toString()).build()

    @Test
    fun aTapSurvivesRecreationAndIsTakenOnce() {
        val saved = SavedStateHandle()
        AlertTaps(saved).offer(tap)
        // A recreated activity (or a restored process) finds the same tap in saved state.
        val restored = AlertTaps(saved)
        assertEquals(tap, restored.pending)
        assertEquals(tap, restored.take())
        assertNull(restored.take())
        assertNull(AlertTaps(saved).pending)
        restored.offer(null)
        assertNull(restored.pending)
    }

    @Test
    fun onlyAFreshTapIntentIsRead() {
        val action = AlertNotifier.ACTION_OPEN_ALERT
        assertEquals(tap, AlertNotifier.tapOf(action, 0, BINDING, ALERT_1))
        assertNull(AlertNotifier.tapOf(action, Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY, BINDING, ALERT_1))
        assertNull(AlertNotifier.tapOf(Intent.ACTION_VIEW, 0, BINDING, ALERT_1))
        assertNull(AlertNotifier.tapOf(action, 0, "not-an-id", ALERT_1))
        assertNull(AlertNotifier.tapOf(action, 0, BINDING, null))
    }

    @Test
    fun openingAnotherJobIsHeldWhileTheOpenJobHasUnsavedChanges() {
        val open = JobsState(detail = DetailState(OTHER_JOB))
        assertFalse(unsavedElsewhere(open, null, "", JOB_ID))
        assertFalse(unsavedElsewhere(JobsState(), ItemEditor(), "typed", JOB_ID))
        assertTrue(unsavedElsewhere(JobsState(detail = DetailState(OTHER_JOB, sending = true)), null, "", JOB_ID))
        assertTrue(unsavedElsewhere(open, ItemEditor(), "", JOB_ID))
        assertFalse(unsavedElsewhere(open, ForgetDraft("key"), "", JOB_ID))
        assertTrue(unsavedElsewhere(open, null, "half a note", JOB_ID))
        // The same job is not replaced, so nothing is discarded.
        assertFalse(unsavedElsewhere(JobsState(detail = DetailState(JOB_ID)), ItemEditor(), "text", JOB_ID))
    }

    @Test
    fun aJobOpenedBeforeTheFirstBindKeepsItsWorkTab() {
        val jobPath = "/api/jobs/$JOB_ID"
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID))))
                "GET $jobPath" -> json(200, detailJson(3))
                "GET $jobPath/history" -> json(200, historyJson())
                else -> null
            }
        }.use { h ->
            h.act {
                openJob(JOB_ID)
                selectTab(JobTab.Work)
            }
            h.bind()
            val state = h.await { it.detail?.job != null && it.detail.history is Load.Ready }
            assertEquals(JobTab.Work, state.detail?.tab)
        }
    }

    @Test
    fun aColdStartTapIsValidatedBeforeTheForegroundReadBindsTheModel() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> json(200, alertsJson(ALERT_1 to false))
                else -> null
            }
        }.use { h ->
            val alerts = model(h)
            val routed = mutableListOf<StaffAlertDto?>()
            h.act { alerts.openFromPush(h.workspace, ALERT_1) { routed += it } }
            h.waitFor { routed.isNotEmpty() }
            assertEquals(ALERT_1, routed.single()?.id)
            h.done(alerts)
        }
    }

    @Test
    fun aFailedReadNeverOpensFromTheCachedList() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> {
                    if (reads.incrementAndGet() == 1) json(200, alertsJson(ALERT_1 to false)) else json(500, "{}")
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val alerts = model(h)
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 1 && !alerts.state.loading }
            val routed = mutableListOf<StaffAlertDto?>()
            h.act { alerts.openFromPush(h.workspace, ALERT_1) { routed += it } }
            h.waitFor { routed.isNotEmpty() }
            assertEquals(listOf(null), routed)
            assertNotNull(alerts.state.alerts)
            h.done(alerts)
        }
    }

    @Test
    fun aServerCooldownHoldsMarkAllReadAndPushReads() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> if (reads.incrementAndGet() == 1) json(200, alertsJson(ALERT_1 to false)) else cooldown(COOL_S)
                "POST /api/alerts/read" -> empty(204)
                else -> null
            }
        }.use { h ->
            val alerts = model(h)
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 1 && !alerts.state.loading }
            h.act { alerts.refresh() }
            h.waitFor { alerts.state.retryAt != null && !alerts.state.loading }
            val routed = mutableListOf<StaffAlertDto?>()
            h.act {
                alerts.markAllRead()
                alerts.openFromPush(h.workspace, ALERT_1) { routed += it }
            }
            assertEquals(listOf(null), routed)
            assertFalse(alerts.state.marking)
            assertTrue(h.requests("/api/alerts/read").isEmpty())
            // Opening the row still opens the job, but nothing is marked read inside the cooldown.
            val opened = mutableListOf<String>()
            h.act { alerts.open(checkNotNull(alerts.state.alerts).alerts.first()) { opened += it } }
            assertEquals(listOf(JOB_ID), opened)
            assertEquals(1, alerts.state.unread)
            assertTrue(h.requests("/api/alerts/$ALERT_1/read").isEmpty())
            assertEquals(2, reads.get())
            h.done(alerts)
        }
    }

    @Test
    fun aCooldownTimerFromAnEndedWorkspaceCannotClearTheNextOne() {
        val reads = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> if (reads.incrementAndGet() == 1) cooldown(1) else cooldown(COOL_S)
                else -> null
            }
        }.use { h ->
            val alerts = model(h)
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.retryAt != null }
            h.act { alerts.reset() }
            h.install("a2", "r2", "s2")
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { reads.get() == 2 && alerts.state.retryAt != null }
            Thread.sleep(SHORT_COOLDOWN_MS)
            assertNotNull(alerts.state.retryAt)
            h.done(alerts)
        }
    }

    @Test
    fun onlyTheLatestTapRoutes() {
        val reads = AtomicInteger()
        val gate = CountDownLatch(1)
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> {
                    if (reads.incrementAndGet() == 1) gate.await(5, TimeUnit.SECONDS)
                    json(200, alertsJson(ALERT_1 to false, ALERT_2 to false))
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val alerts = model(h)
            val routed = mutableListOf<StaffAlertDto?>()
            h.act { alerts.openFromPush(h.workspace, ALERT_1) { routed += it } }
            h.waitFor { reads.get() == 1 }
            h.act { alerts.openFromPush(h.workspace, ALERT_2) { routed += it } }
            h.waitFor { routed.isNotEmpty() }
            gate.countDown()
            Thread.sleep(SHORT_COOLDOWN_MS / 3)
            assertEquals(listOf(ALERT_2), routed.map { it?.id })
            h.done(alerts)
        }
    }

    @Test
    fun readingOneAlertLowersTheServerCountByOne() {
        val page = """{"unreadCount":5,"alerts":[${alertJson(ALERT_1)},${alertJson(ALERT_2, read = true)}]}"""
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/alerts" -> json(200, page)
                "POST /api/alerts/$ALERT_1/read" -> empty(204)
                else -> null
            }
        }.use { h ->
            val alerts = model(h)
            h.act { alerts.foreground(h.workspace) }
            h.waitFor { alerts.state.unread == 5 }
            h.act { alerts.open(checkNotNull(alerts.state.alerts).alerts.first()) { } }
            assertEquals(4, alerts.state.unread)
            h.done(alerts)
        }
    }

    private companion object {
        const val BINDING = "b1000000-0000-0000-0000-000000000001"
        const val COOL_S = 30
        const val SHORT_COOLDOWN_MS = 1_500L
    }
}

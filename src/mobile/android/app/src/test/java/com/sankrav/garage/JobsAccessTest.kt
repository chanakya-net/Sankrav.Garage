package com.sankrav.garage

import com.sankrav.garage.core.api.JobEventDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.jobs.JobsState
import com.sankrav.garage.features.jobs.Load
import com.sankrav.garage.features.jobs.StatusFilter
import com.sankrav.garage.features.jobs.historyTimeline
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/** Lost access must leave no trace of the job anywhere, and changes must reach the Job Book without a reload flash. */
internal class JobsAccessTest {
    private val jobPath = "/api/jobs/$JOB_ID"
    private val gone = """{"code":"Job.NotFound"}"""

    private fun ids(state: JobsState) =
        state.book.book
            ?.jobs
            ?.map { it.id }
            .orEmpty()

    private fun opened(harness: JobsHarness): JobsState {
        harness.bind()
        harness.await { it.book.book != null && !it.book.loading }
        harness.act { select(JOB_ID) }
        return harness.await { it.detail?.job != null && it.detail.history is Load.Ready }
    }

    @Test
    fun lostAccessEvictsTheRowEvenWhenTheListReloadFails() {
        val revoked = AtomicBoolean(false)
        JobsHarness(role = "Mechanic") { request ->
            when {
                route(request) == "GET /api/jobs" && revoked.get() -> json(503, """{"code":"RateLimit.Unavailable"}""")
                route(request) == "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID), summaryJson(OTHER_JOB))))
                route(request) == "GET $jobPath" -> json(200, detailJson(3))
                route(request) == "GET $jobPath/history" -> json(200, historyJson())
                route(request) == "POST $jobPath/status" -> json(404, gone).also { revoked.set(true) }
                else -> null
            }
        }.use { harness ->
            opened(harness)
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val state = harness.await { it.detail == null && !it.book.loading && it.book.problem != null }
            assertEquals(listOf(OTHER_JOB), ids(state))
        }
    }

    @Test
    fun lateOlderListCannotBringBackARevokedJob() {
        val release = CountDownLatch(1)
        val lists = AtomicInteger()
        JobsHarness(role = "Mechanic") { request ->
            when (route(request)) {
                "GET /api/jobs" -> {
                    when (lists.incrementAndGet()) {
                        1 -> {
                            json(200, bookJson(listOf(summaryJson(JOB_ID), summaryJson(OTHER_JOB))))
                        }

                        2 -> {
                            release.await(WAIT_SECONDS, TimeUnit.SECONDS)
                            json(200, bookJson(listOf(summaryJson(JOB_ID), summaryJson(OTHER_JOB))))
                        }

                        else -> {
                            json(503, """{"code":"RateLimit.Unavailable"}""")
                        }
                    }
                }

                "GET $jobPath" -> {
                    json(404, gone)
                }

                "GET $jobPath/history" -> {
                    json(404, gone)
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.book != null && !it.book.loading }
            harness.act { refresh() }
            harness.waitFor { lists.get() >= 2 }
            harness.act { select(JOB_ID) }
            harness.await { it.detail == null && it.notice != null }
            release.countDown()
            Thread.sleep(SETTLE_MS)
            assertFalse(ids(harness.model.state.value).contains(JOB_ID))
        }
    }

    @Test
    fun forbiddenListClearsEveryRowAndTheOpenJob() {
        val forbidden = AtomicBoolean(false)
        JobsHarness { request ->
            when {
                route(request) == "GET /api/jobs" && forbidden.get() -> json(403, """{"code":"Auth.Forbidden"}""")
                route(request) == "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID))))
                route(request) == "GET $jobPath" -> json(200, detailJson(3))
                route(request) == "GET $jobPath/history" -> json(200, historyJson())
                else -> null
            }
        }.use { harness ->
            opened(harness)
            forbidden.set(true)
            harness.act { refresh() }
            val state = harness.await { !it.book.loading && it.book.problem != null }
            assertTrue(ids(state).isEmpty())
            assertNull(state.detail)
        }
    }

    @Test
    fun openJobMissingFromAFreshListIsRecheckedAndEvicted() {
        val removed = AtomicBoolean(false)
        JobsHarness(role = "Mechanic") { request ->
            when {
                route(request) == "GET /api/jobs" && removed.get() -> json(200, bookJson(listOf(summaryJson(OTHER_JOB))))
                route(request) == "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID), summaryJson(OTHER_JOB))))
                route(request) == "GET $jobPath" -> if (removed.get()) json(404, gone) else json(200, detailJson(3))
                route(request) == "GET $jobPath/history" -> json(200, historyJson())
                else -> null
            }
        }.use { harness ->
            opened(harness)
            removed.set(true)
            harness.act { refresh() }
            val state = harness.await { it.detail == null }
            assertEquals(listOf(OTHER_JOB), ids(state))
            assertEquals(R.string.jobs_access_lost, state.notice?.message)
        }
    }

    @Test
    fun historyReportingLostAccessEvictsTheRow() {
        JobsHarness(role = "Mechanic") { request ->
            when (route(request)) {
                "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID), summaryJson(OTHER_JOB))))
                "GET $jobPath" -> json(200, detailJson(3))
                "GET $jobPath/history" -> json(404, gone)
                else -> null
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.book != null && !it.book.loading }
            harness.act { select(JOB_ID) }
            val state = harness.await { it.detail == null && it.notice != null }
            assertFalse(ids(state).contains(JOB_ID))
        }
    }

    @Test
    fun openingAJobRefreshesTheBookWithTheSameQueryWithoutEmptyingIt() {
        val opened = AtomicBoolean(false)
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> {
                    val rows = listOf(summaryJson(OTHER_JOB)) + listOfNotNull(summaryJson(JOB_ID).takeIf { opened.get() })
                    json(200, bookJson(rows))
                }

                "GET $jobPath" -> {
                    json(200, detailJson(1))
                }

                "GET $jobPath/history" -> {
                    json(200, historyJson())
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.book != null && !it.book.loading }
            harness.act { setFilter(StatusFilter.All) }
            harness.await { !it.book.loading && it.book.filter == StatusFilter.All }
            val before = harness.requests("/api/jobs").size
            opened.set(true)
            harness.act { openJob(JOB_ID) }
            assertNotNull("rows stay on screen while the book refreshes", harness.model.state.value.book.book)
            val state = harness.await { ids(it).contains(JOB_ID) }
            assertEquals(StatusFilter.All, state.book.filter)
            val last = harness.requests("/api/jobs").last().url
            assertEquals(before + 1, harness.requests("/api/jobs").size)
            assertNull(last.queryParameter("status"))
        }
    }

    @Test
    fun savedChangeUpdatesTheRowAtOnce() {
        val lists = CopyOnWriteArrayList<RecordedRequest>()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> {
                    lists += request
                    // The reload after the save is slow, so the row must already show the new status.
                    if (lists.size > 2) Thread.sleep(SLOW_MS)
                    json(200, bookJson(listOf(summaryJson(JOB_ID))))
                }

                "GET $jobPath" -> {
                    json(200, detailJson(3))
                }

                "GET $jobPath/history" -> {
                    json(200, historyJson())
                }

                "POST $jobPath/status" -> {
                    json(200, detailJson(4, status = "InProgress", allowed = listOf("WorkComplete")))
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            opened(harness)
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val state = harness.await { it.detail?.job?.revision == 4 }
            assertEquals(
                JobWorkStatus.InProgress,
                state.book.book
                    ?.jobs
                    ?.single()
                    ?.workStatus,
            )
        }
    }

    @Test
    fun mechanicSeesThePricesTheServerSendsButNeverAPriceChange() {
        val events =
            garageJsonEvents(
                """
                [{"id":"p1","kind":"LineChanged","changes":[{"field":"unitPricePaise","from":"10000","to":"25000"},
                {"field":"priceChanged","from":"10000","to":"25000"}],"memberName":"Asha","at":"2026-12-17T10:00:00Z"}]
                """.trimIndent(),
            )
        val view = historyTimeline(events, "Asia/Kolkata", Locale.ENGLISH).single()
        val (price, changed) = view.changes
        assertTrue(price.to is TextValue.Literal)
        assertTrue((price.to as TextValue.Literal).text.contains("250"))
        assertTrue(changed.redacted)
        assertEquals(TextValue.Resource(R.string.jobs_history_price_changed_hidden), changed.to)
    }

    private fun garageJsonEvents(body: String) = garageJson.decodeFromString<List<JobEventDto>>(body)

    private companion object {
        const val WAIT_SECONDS = 5L
        const val SETTLE_MS = 500L
        const val SLOW_MS = 1_500L
    }
}

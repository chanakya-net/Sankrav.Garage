package com.sankrav.garage

import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.features.jobs.Load
import com.sankrav.garage.features.jobs.StatusFilter
import com.sankrav.garage.features.jobs.rowFacts
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.Locale
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

internal class JobsModelTest {
    private fun loaded(harness: JobsHarness) = harness.await { it.book.book != null && !it.book.loading }

    @Test
    fun queryUsesServerParameterNames() {
        JobsHarness { request -> if (route(request) == "GET /api/jobs") json(200, bookJson(emptyList())) else null }.use { harness ->
            harness.bind()
            loaded(harness)
            val first = harness.requests("/api/jobs").single().url
            assertEquals("Open,InProgress,WorkComplete", first.queryParameter("status"))
            assertNull(first.queryParameter("assigned"))
            assertNull(first.queryParameter("search"))
            assertNull(first.queryParameter("statuses"))
            harness.act {
                setFilter(StatusFilter.All)
                toggleMine()
                search("  mh12 ")
            }
            harness.waitFor { harness.requests("/api/jobs").any { it.url.queryParameter("search") == "mh12" } }
            harness.await { it.book.search == "  mh12 " && !it.book.loading }
            val last = harness.requests("/api/jobs").last().url
            assertNull(last.queryParameter("status"))
            assertEquals("me", last.queryParameter("assigned"))
            assertEquals("mh12", last.queryParameter("search"))
            assertEquals(setOf("assigned", "search"), last.queryParameterNames)
        }
    }

    @Test
    fun searchIsLimitedAndDebounced() {
        JobsHarness { request -> if (route(request) == "GET /api/jobs") json(200, bookJson(emptyList())) else null }.use { harness ->
            harness.bind()
            loaded(harness)
            harness.act {
                search("a")
                search("ab")
                search("x".repeat(150))
            }
            harness.waitFor { harness.requests("/api/jobs").size == 2 }
            Thread.sleep(SETTLE_MS)
            val searches = harness.requests("/api/jobs").mapNotNull { it.url.queryParameter("search") }
            assertEquals(listOf("x".repeat(100)), searches)
            assertEquals(100, harness.model.state.value.book.search.length)
        }
    }

    @Test
    fun latestSearchWinsOverSlowerEarlierReply() {
        JobsHarness { request ->
            if (route(request) != "GET /api/jobs") return@JobsHarness null
            when (request.url.queryParameter("search")) {
                "MH" -> {
                    Thread.sleep(SLOW_MS)
                    json(200, bookJson(listOf(summaryJson(OTHER_JOB, plate = "MH12AB1234"))))
                }

                "KA" -> {
                    json(200, bookJson(listOf(summaryJson(JOB_ID, plate = "KA01AB1234"))))
                }

                else -> {
                    json(200, bookJson(emptyList()))
                }
            }
        }.use { harness ->
            harness.bind()
            loaded(harness)
            harness.act { search("MH") }
            harness.waitFor { harness.requests("/api/jobs").any { it.url.queryParameter("search") == "MH" } }
            harness.act { search("KA") }
            harness.await {
                it.book.book
                    ?.jobs
                    ?.singleOrNull()
                    ?.registrationNumber == "KA01AB1234" && !it.book.loading
            }
            Thread.sleep(SLOW_MS + SETTLE_MS)
            val book = harness.model.state.value.book
            assertEquals("KA", book.search)
            assertEquals(listOf("KA01AB1234"), book.book?.jobs?.map { it.registrationNumber })
        }
    }

    @Test
    fun staleWorkspaceReplyIsIgnored() {
        val release = CountDownLatch(1)
        JobsHarness { request ->
            if (route(request) != "GET /api/jobs") return@JobsHarness null
            if (request.headers["Authorization"] == "Bearer a1") {
                release.await(WAIT_SECONDS, TimeUnit.SECONDS)
                json(200, bookJson(listOf(summaryJson(OTHER_JOB, plate = "OLD1"))))
            } else {
                json(200, bookJson(listOf(summaryJson(JOB_ID, plate = "NEW1"))))
            }
        }.use { harness ->
            harness.bind()
            harness.waitFor { harness.requests("/api/jobs").isNotEmpty() }
            harness.install("a2", "r2", "s2")
            val next = harness.workspace
            harness.act {
                reset()
                bind(next)
            }
            harness.await {
                it.book.book
                    ?.jobs
                    ?.firstOrNull()
                    ?.registrationNumber == "NEW1"
            }
            release.countDown()
            Thread.sleep(SETTLE_MS)
            val state = harness.model.state.value
            assertEquals(next.epoch, state.epoch)
            assertEquals(
                listOf("NEW1"),
                state.book.book
                    ?.jobs
                    ?.map { it.registrationNumber },
            )
        }
    }

    @Test
    fun mechanicHasNoMyJobsFilter() {
        JobsHarness(role = "Mechanic") { request ->
            if (route(request) == "GET /api/jobs") json(200, bookJson(emptyList())) else null
        }.use { harness ->
            harness.bind()
            val state = loaded(harness)
            assertTrue(state.mechanic)
            assertFalse(state.desk)
            assertFalse(state.seesAgeing)
            harness.act { toggleMine() }
            Thread.sleep(SETTLE_MS)
            assertFalse(harness.model.state.value.book.mine)
            assertEquals(1, harness.requests("/api/jobs").size)
            assertNull(
                harness
                    .requests("/api/jobs")
                    .single()
                    .url
                    .queryParameter("assigned"),
            )
        }
    }

    @Test
    fun ageingFollowsRoleAndServerFlagOnly() {
        val flagged = garageJson.decodeFromString<JobSummaryDto>(summaryJson(JOB_ID, isAgeing = true, daysOpen = 9))
        val old = garageJson.decodeFromString<JobSummaryDto>(summaryJson(OTHER_JOB, isAgeing = false, daysOpen = 90))
        val now = Instant.parse("2026-12-12T06:00:00Z")
        assertTrue(rowFacts(flagged, "Asia/Kolkata", seesAgeing = true, now, Locale.ENGLISH).ageing)
        assertFalse(rowFacts(flagged, "Asia/Kolkata", seesAgeing = false, now, Locale.ENGLISH).ageing)
        assertFalse(rowFacts(old, "Asia/Kolkata", seesAgeing = true, now, Locale.ENGLISH).ageing)
        for ((role, sees) in mapOf("Owner" to true, "Manager" to true, "Adviser" to false)) {
            JobsHarness(role = role) { request -> if (route(request) == "GET /api/jobs") json(200, bookJson(emptyList())) else null }.use {
                it.bind()
                val state = loaded(it)
                assertEquals(role, sees, state.seesAgeing)
                assertTrue(role, state.desk)
            }
        }
    }

    @Test
    fun bookAtTwoHundredOffersRefinement() {
        val jobs = List(200) { index -> summaryJson("%08d-0000-0000-0000-000000000000".format(index)) }
        JobsHarness { request -> if (route(request) == "GET /api/jobs") json(200, bookJson(jobs)) else null }.use { harness ->
            harness.bind()
            val book = checkNotNull(loaded(harness).book.book)
            assertEquals(200, book.jobs.size)
            assertTrue(book.atCap)
            assertTrue(
                harness
                    .requests("/api/jobs")
                    .single()
                    .url.queryParameterNames
                    .all { it in setOf("status", "assigned", "search") },
            )
        }
    }

    @Test
    fun failedRefreshKeepsTheList() {
        val failing = AtomicBoolean(false)
        JobsHarness { request ->
            when {
                route(request) != "GET /api/jobs" -> null
                failing.get() -> json(503, """{"code":"RateLimit.Unavailable"}""")
                else -> json(200, bookJson(listOf(summaryJson(JOB_ID))))
            }
        }.use { harness ->
            harness.bind()
            loaded(harness)
            failing.set(true)
            harness.act { refresh() }
            val state = harness.await { it.book.problem != null }
            assertEquals(
                listOf(JOB_ID),
                state.book.book
                    ?.jobs
                    ?.map { it.id },
            )
            assertEquals(R.string.error_rate_limit_unavailable, state.book.problem?.message)
            assertFalse(state.book.refreshing)
        }
    }

    @Test
    fun lostAccessClearsCachedJobAndRefreshesList() {
        val removed = AtomicBoolean(false)
        val jobPath = "/api/jobs/$JOB_ID"
        JobsHarness(role = "Mechanic") { request ->
            val gone = json(404, """{"code":"Job.NotFound"}""")
            when (route(request)) {
                "GET /api/jobs" -> json(200, bookJson(if (removed.get()) emptyList() else listOf(summaryJson(JOB_ID))))
                "GET $jobPath" -> if (removed.get()) gone else json(200, detailJson(3))
                "GET $jobPath/history" -> if (removed.get()) gone else json(200, historyJson())
                "POST $jobPath/status" -> gone.also { removed.set(true) }
                else -> null
            }
        }.use { harness ->
            harness.bind()
            loaded(harness)
            harness.act { select(JOB_ID) }
            harness.await { it.detail?.job != null && it.detail.history is Load.Ready }
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val cleared =
                harness.await {
                    it.detail == null && it.book.book
                        ?.jobs
                        ?.isEmpty() == true
                }
            assertEquals(R.string.jobs_access_lost, cleared.notice?.message)
            val first = checkNotNull(cleared.notice).id
            // Reopening asks for the detail and the history at once. Whichever 404 lands first revokes the job and
            // cancels the other read, possibly before it is sent, so only the outcome is asserted: a fresh lost-access
            // notice, no detail and no row.
            harness.act { select(JOB_ID) }
            val reopened = harness.await { (it.notice?.id ?: 0) > first }
            assertNull(reopened.detail)
            assertEquals(R.string.jobs_access_lost, reopened.notice?.message)
            assertTrue(
                reopened.book.book
                    ?.jobs
                    .orEmpty()
                    .none { it.id == JOB_ID },
            )
            assertTrue(harness.requests(jobPath).size + harness.requests("$jobPath/history").size >= 3)
        }
    }

    private companion object {
        const val SLOW_MS = 800L
        const val SETTLE_MS = 400L
        const val WAIT_SECONDS = 5L
    }
}

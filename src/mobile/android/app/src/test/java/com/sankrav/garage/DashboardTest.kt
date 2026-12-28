package com.sankrav.garage

import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.features.jobs.JobCounts
import com.sankrav.garage.features.jobs.StatusFilter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

internal class DashboardTest {
    @Test
    fun deliveredShowsNeitherActiveRowsNorEmptyResultsWhilePendingOrFailed() {
        val release = CountDownLatch(1)
        val failRefresh = AtomicBoolean()
        JobsHarness { request ->
            if (request.url.queryParameter("status") == "Delivered") {
                release.await(3, TimeUnit.SECONDS)
                json(503, """{"code":"RateLimit.Unavailable"}""")
            } else if (failRefresh.get()) {
                json(503, """{"code":"RateLimit.Unavailable"}""")
            } else {
                json(200, bookJson(listOf(summaryJson(JOB_ID))))
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.overview != null }
            failRefresh.set(true)
            harness.act { refresh() }
            harness.await { it.book.problem != null && !it.book.loading }
            harness.act { setFilter(StatusFilter.Only(JobWorkStatus.Delivered)) }
            val pending = harness.await { it.book.loading }
            assertNull(pending.book.problem)
            assertNull(pending.book.matchingBook)
            release.countDown()
            val failed = harness.await { it.book.problem != null && !it.book.loading }
            assertNull(failed.book.matchingBook)
            assertEquals(1, failed.book.overview?.active)
        }
    }

    @Test
    fun cappedActiveListIsNotRequestedAgainForEachFilterAndSearch() {
        val rows =
            List(JobBookDto.JOB_BOOK_CAP) {
                summaryJson(
                    java.util.UUID
                        .randomUUID()
                        .toString(),
                )
            }
        JobsHarness { request ->
            val active =
                request.url
                    .queryParameter("status")
                    .orEmpty()
                    .contains(",")
            json(200, bookJson(if (active) rows else emptyList()))
        }.use { harness ->
            harness.bind()
            val initial = harness.await { it.book.matchingBook != null }
            assertNull(initial.book.overview)
            harness.act { setFilter(StatusFilter.Only(JobWorkStatus.Open)) }
            harness.await { it.book.matchingBook != null }
            harness.act { search("MH12") }
            harness.await { it.book.matchingBook != null }
            Thread.sleep(SETTLE_MS)
            assertEquals(3, harness.requests("/api/jobs").size)
        }
    }

    @Test
    fun filteredRowsAppearBeforeTotalsAndLateTotalsCannotOverwriteANewerLoad() {
        val hold = AtomicBoolean()
        val started = CountDownLatch(1)
        val release = CountDownLatch(1)
        JobsHarness { request ->
            val filtered = request.url.queryParameter("status") == "Open"
            if (!filtered && hold.compareAndSet(true, false)) {
                started.countDown()
                release.await(3, TimeUnit.SECONDS)
                json(200, bookJson(emptyList()))
            } else {
                json(200, bookJson(listOf(summaryJson(if (hold.get()) OTHER_JOB else JOB_ID))))
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.overview != null }
            harness.act { setFilter(StatusFilter.Only(JobWorkStatus.Open)) }
            harness.await { it.book.matchingBook != null }
            hold.set(true)
            harness.act { refresh() }
            try {
                assertTrue(started.await(3, TimeUnit.SECONDS))
                val book = harness.model.state.value.book
                assertEquals(false, book.loading)
                assertEquals(
                    OTHER_JOB,
                    book.matchingBook
                        ?.jobs
                        ?.single()
                        ?.id,
                )
                harness.act { clearFilters() }
                harness.await {
                    it.book.matchingBook
                        ?.jobs
                        ?.singleOrNull()
                        ?.id == JOB_ID && !it.book.loading
                }
            } finally {
                release.countDown()
            }
            Thread.sleep(SETTLE_MS)
            assertEquals(
                1,
                harness.model.state.value.book.overview
                    ?.active,
            )
        }
    }

    @Test
    fun saveAndRevocationRefreshTotalsUnderSingleStatus() {
        val saved = AtomicBoolean()
        val revoked = AtomicBoolean()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> {
                    val status = if (saved.get()) "InProgress" else "Open"
                    val matches =
                        request.url
                            .queryParameter("status")
                            .orEmpty()
                            .split(",")
                            .contains(status)
                    val row = summaryJson(JOB_ID, status = status).takeIf { matches && !revoked.get() }
                    json(200, bookJson(listOfNotNull(row)))
                }

                "GET /api/jobs/$JOB_ID" -> {
                    json(200, detailJson(3, status = if (saved.get()) "InProgress" else "Open"))
                }

                "GET /api/jobs/$JOB_ID/history" -> {
                    json(200, historyJson())
                }

                "POST /api/jobs/$JOB_ID/status" -> {
                    json(200, detailJson(4, status = "InProgress")).also { saved.set(true) }
                }

                else -> {
                    null
                }
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.overview != null }
            harness.act { setFilter(StatusFilter.Only(JobWorkStatus.Open)) }
            harness.await { it.book.matchingBook != null }
            harness.act { select(JOB_ID) }
            harness.await { it.detail?.job != null }
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val moved = harness.await { it.book.overview?.inProgress == 1 && !it.book.loading }
            assertTrue(checkNotNull(moved.book.matchingBook).jobs.isEmpty())
            revoked.set(true)
            harness.act { loseAccess(JOB_ID) }
            val lost = harness.await { it.book.overview?.active == 0 && !it.book.loading }
            assertEquals(JobCounts(0, 0, 0, 0), lost.book.overview)
            revoked.set(false)
            harness.act { refresh() }
            harness.await { it.book.overview?.inProgress == 1 && !it.book.loading }
        }
    }

    private companion object {
        const val SETTLE_MS = 500L
    }
}

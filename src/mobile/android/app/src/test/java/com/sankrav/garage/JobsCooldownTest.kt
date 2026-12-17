package com.sankrav.garage

import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.features.jobs.Load
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.concurrent.atomic.AtomicInteger

/** SPEC 7.3: inside the server's Retry-After the Job Book and job commands send nothing until it passes. */
internal class JobsCooldownTest {
    private val jobPath = "/api/jobs/$JOB_ID"

    private fun tooMany(): MockResponse =
        MockResponse
            .Builder()
            .code(429)
            .addHeader("Content-Type", "application/json")
            .addHeader("Retry-After", RETRY_SECONDS.toString())
            .body("""{"code":"RateLimit.Exceeded"}""")
            .build()

    @Test
    fun searchAndRefreshWaitOutTheListRetryAfter() {
        val lists = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> if (lists.incrementAndGet() == 1) json(200, bookJson(listOf(summaryJson(JOB_ID)))) else tooMany()
                else -> null
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.book != null && !it.book.loading }
            harness.act { refresh() }
            val limited = harness.await { it.book.problem != null && !it.book.loading }
            assertTrue(checkNotNull(limited.book.retryAt).isAfter(Instant.now().plusSeconds(RETRY_SECONDS - SLACK)))
            assertEquals(
                "the rows stay on screen",
                listOf(JOB_ID),
                limited.book.book
                    ?.jobs
                    ?.map { it.id },
            )
            val before = harness.requests("/api/jobs").size
            harness.act {
                search("MH12")
                refresh()
            }
            Thread.sleep(QUIET_MS)
            assertEquals("no list request inside the Retry-After", before, harness.requests("/api/jobs").size)
            harness.act { reset() }
            assertNull("reset clears the cooldown with the workspace", harness.model.state.value.book.retryAt)
        }
    }

    @Test
    fun jobCommandsAreRefusedAndReadsWaitDuringRetryAfter() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID))))
                "GET $jobPath" -> json(200, detailJson(3))
                "GET $jobPath/history" -> json(200, historyJson())
                "POST $jobPath/status" -> tooMany()
                else -> null
            }
        }.use { harness ->
            harness.bind()
            harness.await { it.book.book != null && !it.book.loading }
            harness.act { select(JOB_ID) }
            harness.await { it.detail?.job != null && it.detail.history is Load.Ready }
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val limited = harness.await { it.detail?.sending == false && it.detail.problem != null }
            assertNotNull(limited.jobRetryAt)
            val reads = harness.requests(jobPath).size + harness.requests("$jobPath/history").size
            harness.act {
                moveStatus(JobWorkStatus.InProgress)
                refreshJob()
            }
            Thread.sleep(QUIET_MS)
            assertEquals("no command inside the Retry-After", 1, harness.requests("$jobPath/status").size)
            assertEquals("reads wait it out", reads, harness.requests(jobPath).size + harness.requests("$jobPath/history").size)
            harness.act { reset() }
            assertNull(harness.model.state.value.jobRetryAt)
        }
    }

    private companion object {
        const val RETRY_SECONDS = 120L
        const val SLACK = 10L
        const val QUIET_MS = 1_500L
    }
}

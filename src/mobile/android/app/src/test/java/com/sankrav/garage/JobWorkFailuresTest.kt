package com.sankrav.garage

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobWorkDto
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkDraft
import com.sankrav.garage.features.work.WorkHost
import com.sankrav.garage.features.work.WorkModel
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

internal class JobWorkFailuresTest {
    private val work = garageJson.decodeFromString<JobWorkDto>(workJson())
    private val line = work.lines.single()
    private val path = "/api/jobs/$JOB_ID"
    private val reads = AtomicInteger()
    private val applied = AtomicInteger()
    private val refreshes = AtomicInteger()
    private val customers = AtomicInteger()
    private val writes = AtomicInteger()

    private fun harness(
        response: MockResponse,
        initial: JobWorkDto = work,
        refreshed: JobWorkDto = initial,
    ) = JobsHarness { request ->
        when (route(request)) {
            "GET /api/favourites" -> {
                json(503, "{}")
            }

            "GET $path/work" -> {
                val count = reads.incrementAndGet()
                val dto = if (count == 1) initial else refreshed.copy(revision = refreshed.revision + count - 2)
                json(200, garageJson.encodeToString(JobWorkDto.serializer(), dto))
            }

            else -> {
                writes.incrementAndGet()
                response
            }
        }
    }

    private fun start(harness: JobsHarness): WorkModel {
        val api = GarageApi(harness.server.url("/api/").toString(), "test")
        val journal = OperationJournal(FakeOperationDao(), FakeDraftDao(), XorCipher(), FakeTransactor())
        val model = WorkModel(api, harness.session, journal)
        val host = WorkHost({ refreshes.incrementAndGet() }, { applied.incrementAndGet() }, {}, { customers.incrementAndGet() })
        harness.act { model.bind(harness.workspace, garageJson.decodeFromString<JobDetailDto>(detailJson(2)), host) }
        harness.waitFor { !model.state.busy }
        assertTrue(model.state.writeable)
        return model
    }

    private fun submit(
        harness: JobsHarness,
        draft: WorkDraft,
    ): WorkModel {
        val model = start(harness)
        harness.act {
            model.edit(draft)
            model.save("en")
        }
        harness.waitFor { !model.state.busy }
        assertEquals(1, writes.get())
        return model
    }

    @Test
    fun negativeTotalReloadsCurrentUseAndResetsCorrection() {
        val approved = line.copy(status = "Covered")
        val initial = work.copy(lines = listOf(approved))
        val draft = EntryDraft.correction(approved).copy(quantity = "0")
        val updated = work.copy(revision = 3, lines = listOf(approved.copy(usedQuantity = "0.25")))
        harness(json(400, """{"code":"Work.NegativeTotal"}"""), initial, updated).use { h ->
            val model = submit(h, draft)
            assertEquals(R.string.error_work_negative_total, model.state.error)
            assertEquals(EntryDraft.correction(updated.lines.single()), model.state.draft)
            assertEquals(updated, model.state.rules?.work)
            assertFalse(model.state.review)
            h.act { model.save("en") }
            assertEquals(1, writes.get())
        }
    }

    @Test
    fun lineHasWorkReloadsInsteadOfReofferingRemoval() {
        val updated = work.copy(revision = 3, lines = listOf(line.copy(usedQuantity = "1")))
        harness(json(409, """{"code":"Line.HasWork"}"""), refreshed = updated).use { h ->
            val model = submit(h, RemoveItem(line.id))
            assertEquals(R.string.error_line_has_work, model.state.error)
            assertEquals(updated, model.state.rules?.work)
            assertNull(model.state.draft)
            assertTrue(model.state.writeable)
        }
    }

    @Test
    fun olderServerReasonErrorRefreshesWithoutBlockingRetry() {
        val first = work.copy(estimates = emptyList())
        val updated = first.copy(lines = listOf(line.copy(reasonNeeded = null)))
        harness(json(400, """{"code":"Estimate.ReasonsMissing"}"""), first, updated).use { h ->
            val model = start(h)
            h.act { model.estimate("te") }
            h.waitFor { !model.state.busy }
            assertEquals(R.string.error_estimate_reasons_missing, model.state.error)
            assertEquals(emptySet<String>(), model.state.rules?.missing)
            assertTrue(model.state.pending.isEmpty())
            assertEquals(1, writes.get())
        }
    }

    @Test
    fun cancelForbiddenRefreshesRequestPermissionsWithoutEvictingJob() {
        val updated = work.copy(requests = listOf(work.requests.single().copy(canCancel = false)))
        harness(json(403, """{"code":"Approval.CancelForbidden"}"""), refreshed = updated).use { h ->
            val model = start(h)
            h.act { model.request("request", cancel = true) }
            h.waitFor { !model.state.busy }
            assertEquals(R.string.error_approval_cancel_forbidden, model.state.error)
            assertEquals(updated, model.state.rules?.work)
            h.act { model.request("request", cancel = true) }
            assertEquals(1, writes.get())
        }
    }

    @Test
    fun nothingChargedIsADefinitiveRejection() {
        harness(json(400, """{"code":"Completion.NothingCharged"}""")).use { h ->
            val model = submit(h, FinishDraft(false, ""))
            assertEquals(R.string.error_completion_nothing_charged, model.state.error)
            assertTrue(model.state.pending.isEmpty())
            assertTrue(model.state.writeable)
        }
    }

    @Test
    fun conflictWithoutCurrentStillReloadsWorkAndDismissDiscardsReview() {
        val draft = ItemEditor(item = ItemDraft(description = "Coolant", unit = "l"))
        val updated = work.copy(revision = 4)
        harness(json(409, conflictJson(null)), refreshed = updated).use { h ->
            val model = submit(h, draft)
            assertEquals(0, applied.get())
            assertEquals(draft, model.state.draft)
            assertEquals(updated, model.state.rules?.work)
            assertTrue(model.state.review)
            h.act { model.dismiss() }
            assertNull(model.state.error)
            assertNull(model.state.draft)
            assertFalse(model.state.review)
            assertTrue(model.state.writeable)
        }
    }

    @Test
    fun requestKeyCollisionClosesFormAndRequiresReviewOfRetainedRecord() {
        harness(json(409, """{"code":"Job.RequestKeyReused"}""")).use { h ->
            val model = submit(h, FinishDraft(false, "42"))
            assertNull(model.state.draft)
            val pending = model.state.pending.single()
            assertEquals(OperationState.Rejected, pending.state)
            h.act {
                model.retry(pending.id)
                model.edit(ForgetDraft(pending.id))
                model.save("en")
            }
            h.waitFor { !model.state.busy }
            assertEquals(1, writes.get())
            assertTrue(model.state.writeable)
        }
    }

    @Test
    fun successfulWriteUsesReturnedProjectionWithoutRedundantReads() {
        harness(json(200, workJson(3))).use { h ->
            val draft = ItemEditor(item = ItemDraft(description = "Coolant", unit = "l"))
            val model = submit(h, draft)
            assertEquals(1, reads.get())
            assertTrue(h.requests("/api/favourites").size <= 1)
            assertEquals(3, checkNotNull(model.state.rules).work.revision)
            assertTrue(model.state.writeable)
            assertNull(model.state.error)
        }
    }

    @Test
    fun uncertainDeliveryReconcilesAgainstServerWithoutSendingTwice() {
        val handover = work.handover.copy(completedAt = Instant.now(), latestCompletionDocumentId = "completion", externalBillNumber = "42")
        val complete = work.copy(workStatus = JobWorkStatus.WorkComplete, handover = handover)
        val closed = complete.copy(workStatus = JobWorkStatus.Delivered, revision = 3)
        harness(json(200, "{}"), complete, closed).use { h ->
            val model = submit(h, FinishDraft(true, "42"))
            assertEquals(closed, model.state.rules?.work)
            assertNull(model.state.error)
            assertEquals(R.string.work_delivered, model.state.notice)
            assertFalse(model.state.review)
            assertNull(model.state.draft)
            assertEquals(2, reads.get())
            h.act { model.save("en") }
            assertEquals(1, writes.get())
        }
    }

    @Test
    fun throttledRetryOfAnUnknownCompletionKeepsOriginalKeyAndReconcilesOnlyByRead() {
        JobsHarness { request ->
            when (route(request)) {
                "GET $path/work" -> {
                    json(200, workJson())
                }

                "GET /api/favourites" -> {
                    json(200, "[]")
                }

                "POST $path/completion" -> {
                    if (writes.incrementAndGet() == 1) json(201, "{}") else limited(503, "RateLimit.Unavailable")
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val model = submit(h, FinishDraft(false, "42"))
            val original = model.state.pending.single()
            h.act { model.retry(original.id) }
            h.waitFor { !model.state.busy }
            assertTrue(model.state.cooling)
            assertEquals(R.string.work_unconfirmed, model.state.error)
            h.act { model.retry(original.id) }
            h.waitFor { !model.state.cooling && !model.state.busy && !model.state.stale }
            assertEquals(original, model.state.pending.single())
            assertFalse(model.state.writeable)
            assertEquals(2, writes.get())
            val bodies = h.requests("$path/completion").map { checkNotNull(it.body).utf8() }
            assertEquals(listOf(original.body, original.body), bodies)
        }
    }

    @Test
    fun rateLimitUnavailableLeavesCompletionDraftReadyAfterCooldown() {
        throttled(503, "RateLimit.Unavailable", R.string.error_rate_limit_unavailable)
    }

    @Test
    fun tooManyRequestsLeavesCompletionDraftReadyAfterCooldown() {
        throttled(429, "RateLimit.Exceeded", R.string.error_rate_limit_exceeded)
    }

    private fun throttled(
        status: Int,
        code: String,
        error: Int,
    ) {
        val response = limited(status, code)
        harness(response).use { h ->
            val draft = FinishDraft(false, "42")
            val model = submit(h, draft)
            assertEquals(draft, model.state.draft)
            assertEquals(error, model.state.error)
            assertNotNull(model.state.retryAt)
            assertFalse(model.state.writeable)
            h.act { model.save("en") }
            h.waitFor { !model.state.cooling && !model.state.busy }
            assertTrue(model.state.writeable)
            assertEquals(1, writes.get())
            assertEquals(draft, model.state.draft)
            assertTrue(model.state.pending.isEmpty())
        }
    }

    private fun limited(
        status: Int,
        code: String,
    ) = MockResponse
        .Builder()
        .code(status)
        .addHeader("Retry-After", "1")
        .body("""{"code":"$code"}""")
        .build()

    @Test
    fun commandThrottlingWithoutRetryAfterNeverIssuesFollowupReads() {
        val responses = listOf(json(429, """{"code":"RateLimit.Exceeded"}"""), json(503, """{"code":"RateLimit.Unavailable"}"""))
        responses.forEach { response ->
            reads.set(0)
            writes.set(0)
            harness(response).use { h ->
                val draft = FinishDraft(false, "42")
                val model = submit(h, draft)
                assertEquals(draft, model.state.draft)
                assertEquals(0, refreshes.get())
                assertEquals(1, reads.get())
                assertTrue(model.state.writeable)
            }
        }
    }

    @Test
    fun successfulAutomaticReadAfterCooldownClearsRateError() {
        JobsHarness { request ->
            when (route(request)) {
                "GET $path/work" -> if (reads.incrementAndGet() == 2) limited(429, "RateLimit.Exceeded") else json(200, workJson())
                else -> null
            }
        }.use { h ->
            val model = start(h)
            h.act { model.reload() }
            h.waitFor { model.state.cooling }
            assertEquals(R.string.error_rate_limit_exceeded, model.state.error)
            h.waitFor { model.state.writeable }
            assertEquals(3, reads.get())
            assertNull(model.state.error)
        }
    }

    @Test
    fun newlyCompletedDetailClearsEditorAndPreventsStaleCustomerAndLineActions() {
        val closed = work.copy(revision = 3, workStatus = JobWorkStatus.WorkComplete)
        harness(json(400, "{}"), refreshed = closed).use { h ->
            val model = start(h)
            val draft = ItemEditor(item = ItemDraft(description = "Pads", unit = "set"))
            val host = WorkHost({}, {}, {}, { customers.incrementAndGet() })
            val detail = garageJson.decodeFromString<JobDetailDto>(detailJson(3, status = "WorkComplete"))
            h.act {
                model.editCustomer()
                model.edit(draft)
                model.bind(h.workspace, detail, host)
                assertNull(model.state.draft)
            }
            h.waitFor { !model.state.busy }
            assertEquals(closed, model.state.rules?.work)
            h.act {
                model.editCustomer()
                model.edit(draft)
                model.save("en")
                model.request("request", cancel = true)
                model.email()
                model.estimate("en")
            }
            assertEquals(1, customers.get())
            assertEquals(0, writes.get())
            assertNull(model.state.draft)
        }
    }

    @Test
    fun refreshingWhileConfirmingLocalDiscardNeverInvokesRevisionReview() {
        val updated = work.copy(revision = 3)
        harness(json(409, """{"code":"Job.RequestKeyReused"}"""), refreshed = updated).use { h ->
            val model = submit(h, FinishDraft(false, "42"))
            val saved = model.state.pending.single()
            val discard = ForgetDraft(saved.id)
            h.act {
                model.edit(discard)
                model.reload()
            }
            h.waitFor { !model.state.busy }
            assertEquals(discard, model.state.draft)
            assertFalse(model.state.review)
        }
    }

    @Test
    fun completionDuringResumeReplacesTheOlderReadWithoutExposingAnEditor() {
        changeDuringRead(work, work.copy(revision = 3, workStatus = JobWorkStatus.WorkComplete))
    }

    @Test
    fun reopeningDuringResumeUnlocksTheNewerRevision() {
        changeDuringRead(work.copy(workStatus = JobWorkStatus.WorkComplete), work.copy(revision = 3))
    }

    private fun changeDuringRead(
        initial: JobWorkDto,
        latest: JobWorkDto,
    ) {
        val gate = CountDownLatch(1)
        JobsHarness { request ->
            check(route(request) == "GET $path/work")
            val read = reads.incrementAndGet()
            if (read == 2) gate.await(5, TimeUnit.SECONDS)
            val dto = if (read < 3) initial else latest
            json(200, garageJson.encodeToString(JobWorkDto.serializer(), dto))
        }.use { h ->
            val model = start(h)
            val host = WorkHost({}, {}, {})
            val detail = garageJson.decodeFromString<JobDetailDto>(detailJson(latest.revision, status = latest.workStatus.name))
            try {
                h.act { model.resume() }
                h.waitFor { reads.get() == 2 }
                h.act {
                    model.bind(h.workspace, detail, host)
                    model.bind(h.workspace, detail, host)
                    assertFalse(model.state.writeable)
                    if (latest.workStatus == JobWorkStatus.WorkComplete) assertNull(model.state.rules)
                }
            } finally {
                gate.countDown()
            }
            h.waitFor { !model.state.busy && model.state.rules?.work == latest }
            assertEquals(3, reads.get())
            assertNull(model.state.error)
            assertFalse(model.state.stale)
            assertEquals(latest.workStatus == JobWorkStatus.InProgress, model.state.rules?.canEdit)
        }
    }

    @Test
    fun foregroundReadRetainsCommandFeedbackUntilExplicitRefresh() {
        harness(json(200, workJson(3))).use { h ->
            val model = submit(h, ItemEditor(item = ItemDraft(description = "Coolant", unit = "l")))
            val success = checkNotNull(model.state.notice)
            h.act { model.resume() }
            h.waitFor { !model.state.busy }
            assertEquals(success, model.state.notice)
            h.act { model.reload() }
            h.waitFor { !model.state.busy }
            assertNull(model.state.notice)
        }
    }

    @Test
    fun foregroundReadPreservesTheErrorOnARejectedCommand() {
        harness(json(400, """{"code":"Completion.NothingCharged"}""")).use { h ->
            val model = submit(h, FinishDraft(false, ""))
            h.act { model.resume() }
            h.waitFor { !model.state.busy }
            assertEquals(R.string.error_completion_nothing_charged, model.state.error)
        }
    }
}

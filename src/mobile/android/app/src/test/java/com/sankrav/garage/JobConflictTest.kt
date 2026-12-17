package com.sankrav.garage

import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.features.jobs.IntakeField
import com.sankrav.garage.features.jobs.JobChange
import com.sankrav.garage.features.jobs.JobsState
import com.sankrav.garage.features.jobs.Load
import com.sankrav.garage.features.jobs.Sheet
import com.sankrav.garage.features.jobs.blockedReason
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.int
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate
import java.util.concurrent.CopyOnWriteArrayList

internal class JobConflictTest {
    private val jobPath = "/api/jobs/$JOB_ID"

    /** Serves the book, the job at [revision] and its history; [command] answers writes in order. */
    private fun harness(
        revision: Int,
        commands: List<MockResponse>,
        reloads: List<String> = emptyList(),
    ): JobsHarness {
        val pending = CopyOnWriteArrayList(commands)
        val details = CopyOnWriteArrayList(listOf(detailJson(revision)) + reloads)
        return JobsHarness { request: RecordedRequest ->
            when {
                route(request) == "GET /api/jobs" -> json(200, bookJson(listOf(summaryJson(JOB_ID))))
                route(request) == "GET $jobPath" -> json(200, if (details.size > 1) details.removeAt(0) else details.first())
                route(request) == "GET $jobPath/history" -> json(200, historyJson())
                request.method != "GET" -> pending.removeAt(0)
                else -> null
            }
        }
    }

    private fun open(harness: JobsHarness): JobsState {
        harness.bind()
        harness.act { select(JOB_ID) }
        return harness.await { it.detail?.job != null && it.detail.history is Load.Ready }
    }

    private fun bodies(harness: JobsHarness): List<JsonObject> =
        harness.routes.requests.filter { it.method != "GET" && it.url.encodedPath != "/api/auth/sign-out" }.map {
            garageJson.parseToJsonElement(it.body!!.utf8()).jsonObject
        }

    private fun editHandover(
        harness: JobsHarness,
        date: String,
    ) {
        harness.act { startEdit() }
        val form =
            checkNotNull(
                harness.model.state.value.detail
                    ?.edit,
            )
        harness.act {
            editIntake(form.copy(handover = LocalDate.parse(date)))
            saveIntake()
        }
    }

    @Test
    fun reappliesOnlyTheEditedFieldAfterTwoRevisions() {
        // Another adviser changed the complaint (revision 9) and set a delay reason (revision 10) meanwhile.
        val theirs = detailJson(10, complaint = "Brakes squeak and pull left", delay = "WaitingForParts")
        val saved = detailJson(11, complaint = "Brakes squeak and pull left", delay = "WaitingForParts", handover = "2026-12-22")
        harness(8, listOf(json(409, conflictJson(theirs)), json(200, saved))).use { harness ->
            open(harness)
            editHandover(harness, "2026-12-22")
            val conflict = checkNotNull(harness.await { it.detail?.conflict != null }.detail?.conflict)
            assertEquals(setOf(IntakeField.Handover), (conflict.change as JobChange.Intake).fields)
            assertEquals(10, conflict.current.revision)
            harness.act { applyMine() }
            val done = harness.await { it.detail?.job?.revision == 11 && !it.detail.sending }
            val (first, second) = bodies(harness)
            assertEquals(8, first.getValue("expectedRevision").jsonPrimitive.int)
            assertEquals(10, second.getValue("expectedRevision").jsonPrimitive.int)
            val intake = second.getValue("intake").jsonObject
            assertEquals("Brakes squeak and pull left", intake.getValue("complaint").jsonPrimitive.content)
            assertEquals("2026-12-22", second.getValue("expectedHandover").jsonPrimitive.content)
            assertEquals(42000, intake.getValue("odometerKm").jsonPrimitive.int)
            assertTrue(harness.routes.requests.none { route(it) == "POST $jobPath/status" })
            assertEquals(JobDelayReason.WaitingForParts, done.detail?.job?.delayReason)
            assertNull(done.detail?.edit)
            assertNull(done.detail?.conflict)
        }
    }

    @Test
    fun repeatedConflictReopensTheComparison() {
        val second = detailJson(12, complaint = "Noise from the front")
        val third = detailJson(14, complaint = "Noise from the front", handover = "2026-12-21")
        val replies = listOf(detailJson(10), second, third).map { json(409, conflictJson(it)) }
        harness(8, replies).use { harness ->
            open(harness)
            editHandover(harness, "2026-12-22")
            harness.await {
                it.detail
                    ?.conflict
                    ?.current
                    ?.revision == 10
            }
            harness.act { applyMine() }
            val again =
                checkNotNull(
                    harness
                        .await {
                            it.detail
                                ?.conflict
                                ?.current
                                ?.revision == 12
                        }.detail
                        ?.conflict,
                )
            assertEquals(8, again.original.revision)
            harness.act { applyMine() }
            harness.await {
                it.detail
                    ?.conflict
                    ?.current
                    ?.revision == 14
            }
            harness.act { keepTheirs() }
            val kept = harness.await { it.detail?.conflict == null }
            assertEquals(LocalDate.parse("2026-12-21"), kept.detail?.job?.expectedHandover)
            assertNull(kept.detail?.edit)
            assertEquals(listOf(8, 10, 12), bodies(harness).map { it.getValue("expectedRevision").jsonPrimitive.int })
        }
    }

    @Test
    fun conflictWithoutCurrentReloadsBeforeComparing() {
        harness(8, listOf(json(409, conflictJson(null))), reloads = listOf(detailJson(9, status = "InProgress"))).use { harness ->
            open(harness)
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            val conflict = checkNotNull(harness.await { it.detail?.conflict != null }.detail?.conflict)
            assertEquals(9, conflict.current.revision)
            assertEquals(2, harness.requests(jobPath).size)
            harness.act { applyMine() }
            val state = harness.await { it.detail?.conflict == null }
            assertEquals(JobWorkStatus.InProgress, state.detail?.job?.workStatus)
            assertEquals(1, bodies(harness).size)
        }
    }

    @Test
    fun statusMoveOmitsDelayAndApplyMineRechecksAllowedMoves() {
        val closed = detailJson(9, status = "Cancelled", allowed = emptyList())
        harness(8, listOf(json(409, conflictJson(closed)))).use { harness ->
            open(harness)
            harness.act { moveStatus(JobWorkStatus.InProgress) }
            harness.await { it.detail?.conflict != null }
            val body = bodies(harness).single()
            assertEquals(setOf("expectedRevision", "status"), body.keys)
            harness.act { applyMine() }
            val state = harness.await { it.detail?.conflict == null && it.detail?.problem != null }
            assertEquals(R.string.error_job_closed, state.detail?.problem?.message)
            assertEquals(1, bodies(harness).size)
        }
    }

    @Test
    fun delayChangeSendsTheStatusOnScreen() {
        val saved = detailJson(9, delay = "WaitingForApproval")
        harness(8, listOf(json(200, saved))).use { harness ->
            open(harness)
            harness.act { setDelay(JobDelayReason.WaitingForApproval) }
            val state = harness.await { it.detail?.job?.revision == 9 && it.notice != null }
            val body = bodies(harness).single()
            assertEquals("Open", body.getValue("status").jsonPrimitive.content)
            assertEquals("WaitingForApproval", body.getValue("delayReason").jsonPrimitive.content)
            assertEquals(R.string.jobs_detail_saved, state.notice?.message)
        }
    }

    @Test
    fun cancellingAsksFirstAndDeliveryIsNeverAStatusMove() {
        harness(8, listOf(json(200, detailJson(9, status = "Cancelled", allowed = emptyList())))).use { harness ->
            open(harness)
            harness.act {
                moveStatus(JobWorkStatus.Delivered)
                moveStatus(JobWorkStatus.Cancelled)
            }
            assertEquals(Sheet.ConfirmCancel, harness.model.state.value.sheet)
            assertTrue(bodies(harness).isEmpty())
            harness.act { confirmCancel() }
            harness.await { it.detail?.job?.workStatus == JobWorkStatus.Cancelled }
            assertEquals(
                "Cancelled",
                bodies(harness)
                    .single()
                    .getValue("status")
                    .jsonPrimitive.content,
            )
        }
    }

    @Test
    fun onlyAnAllowedReopenCanReapplyOnCompletedWork() {
        val reopen = JobChange.Status(JobWorkStatus.InProgress)
        val desk = garageJson.decodeFromString<JobDetailDto>(detailJson(4, status = "WorkComplete", allowed = listOf("InProgress")))
        val staff = garageJson.decodeFromString<JobDetailDto>(detailJson(4, status = "WorkComplete", allowed = emptyList()))
        assertNull(blockedReason(reopen, desk, desk = true))
        assertEquals(R.string.job_completed_locked, blockedReason(reopen, staff, desk = true))
        assertEquals(R.string.job_completed_locked, blockedReason(reopen, staff, desk = false))
        assertEquals(R.string.job_completed_locked, blockedReason(JobChange.Status(JobWorkStatus.Cancelled), desk, desk = true))
    }
}

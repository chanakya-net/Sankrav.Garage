package com.sankrav.garage

import androidx.work.ExistingWorkPolicy
import androidx.work.WorkInfo
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.outbox.OutboxFiles
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxSender
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.outbox.PendingRun
import com.sankrav.garage.core.outbox.UploadWidth
import com.sankrav.garage.core.outbox.accessLost
import com.sankrav.garage.core.outbox.afterFailure
import com.sankrav.garage.core.outbox.canAttemptRestore
import com.sankrav.garage.core.outbox.drainDelay
import com.sankrav.garage.core.outbox.futureDeadline
import com.sankrav.garage.core.outbox.schedulePolicy
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.SocketTimeoutException
import java.time.Instant

internal class OutboxSenderTest {
    @get:Rule
    val temp = TemporaryFolder()
    private val files by lazy { OutboxFiles(temp.root) }

    private val row =
        OutboxItem(
            "77777777-7777-7777-7777-777777777777",
            "$USER:$WORKSHOP_A",
            MEMBER_A,
            JOB_ID,
            OutboxType.NOTE,
            OutboxState.UPLOADING,
            createdAtEpochMs = 0,
            noteBody = "Job checked",
            claimId = "worker",
            leaseUntilEpochMs = 120_000,
        )
    private val note =
        """{"id":"${row.id}","memberId":"$MEMBER_A","body":"Job checked","authorName":"Asha","createdAt":"2026-12-12T00:00:00Z"}"""

    private fun JobsHarness.sender() = OutboxSender(GarageApi(server.url("/api/").toString(), "test"), session, files)

    @Test
    fun onlyActivePhotosForThisJobDelaySharing() {
        val photos = OutboxState.entries.map { row.copy(itemType = OutboxType.PHOTO, state = it) }
        val queue = photos + row + row.copy(itemType = OutboxType.PHOTO, jobId = "other")
        assertEquals(3, queue.uploadingPhotos(JOB_ID))
        assertEquals(0, photos.filter { it.state == OutboxState.FAILED || it.state == OutboxState.BLOCKED }.uploadingPhotos(JOB_ID))
    }

    @Test
    fun retryLadderRetainsIdentityAndHonoursLongerServerDeadlines() {
        val retry = ApiFailure(429, "RateLimit.Exceeded", retryAt = Instant.ofEpochMilli(800_000))
        val limited = row.afterFailure(retry, 100)
        assertEquals(800_000L, limited.nextRetryAtEpochMs)
        assertEquals(null, limited.claimId)
        assertEquals(null, limited.leaseUntilEpochMs)
        assertEquals(row.id, limited.id)
        assertEquals(row.noteBody, limited.noteBody)
        val errors =
            listOf(
                NetworkFailure(SocketTimeoutException()),
                ApiFailure(408),
                ApiFailure(425),
                ApiFailure(500),
                ApiFailure(400, "Photo.BodyIncomplete"),
                ApiFailure(400, "Photo.StorageUnavailable"),
                ApiFailure(409, "Concurrency.Conflict"),
            )
        val delays = listOf(10_000L, 30_000L, 120_000L, 600_000L, 600_000L, 600_000L, 600_000L)
        errors.forEachIndexed { index, error ->
            val next = row.copy(attemptCount = index).afterFailure(error, 100)
            assertEquals(OutboxState.WAITING, next.state)
            assertEquals(index + 1, next.attemptCount)
            assertEquals(100 + delays[index], next.nextRetryAtEpochMs)
        }
        for (code in listOf("Job.NoteIdTaken", "Photo.IdTaken", "Photo.InvalidFile", "Photo.MetadataPresent")) {
            val failed = row.afterFailure(ApiFailure(409, code), 0)
            assertFalse(failed.canRetry)
            assertEquals(OutboxState.FAILED, failed.state)
        }
    }

    @Test
    fun lockContentionRetriesWithTheNormalBackoff() {
        val next = row.afterFailure(ApiFailure(409, "Concurrency.Conflict"), 100)
        assertEquals(OutboxState.WAITING, next.state)
        assertEquals(100 + 10_000L, next.nextRetryAtEpochMs)
        assertEquals("Concurrency.Conflict", next.errorCode)
        assertTrue(next.canRetry)
    }

    @Test
    fun schedulingNeverReplacesARunningWorker() {
        val running = PendingRun(WorkInfo.State.RUNNING, 0)
        val later = PendingRun(WorkInfo.State.ENQUEUED, 900_000)
        // A firing wake-up with an appended follow-up: REPLACE would cancel the live run.
        assertNull(schedulePolicy(listOf(running, later), 1_000, 500_000, 0))
        assertNull(schedulePolicy(listOf(running, PendingRun(WorkInfo.State.BLOCKED, 0)), 1_000, 500_000, 0))
        assertEquals(ExistingWorkPolicy.APPEND_OR_REPLACE, schedulePolicy(listOf(running), 1_000, 500_000, 0))
        assertEquals(ExistingWorkPolicy.REPLACE, schedulePolicy(listOf(later), 1_000, 500_000, 0))
        assertNull(schedulePolicy(listOf(PendingRun(WorkInfo.State.ENQUEUED, 400_000)), 1_000, 500_000, 0))
        assertEquals(ExistingWorkPolicy.KEEP, schedulePolicy(emptyList(), 1_000, 500_000, 0))
        // An immediate drain replaces only an idle delayed request.
        assertEquals(ExistingWorkPolicy.REPLACE, schedulePolicy(listOf(later), 0, 0, 0))
        assertNull(schedulePolicy(listOf(running, later), 0, 0, 0))
        assertEquals(ExistingWorkPolicy.APPEND_OR_REPLACE, schedulePolicy(listOf(running), 0, 0, 0))
    }

    @Test
    fun timeoutUsesOneLaneUntilThreeSuccessfulUploads() {
        val width = UploadWidth()
        assertEquals(1, width.limit(true, 20_000))
        assertEquals(1, width.limit(false, 200))
        assertEquals(2, width.limit(false, 0))
        assertEquals(3, width.limit(false, 20_000))
        width.record(NetworkFailure(SocketTimeoutException()))
        repeat(3) {
            assertEquals(1, width.limit(false, 20_000))
            width.record(null)
        }
        assertEquals(3, width.limit(false, 20_000))
    }

    @Test
    fun closedJobAcceptsNoteWithOriginalKeyAndMalformedSuccessIsNotRetired() =
        runTest {
            var response = note
            JobsHarness { request ->
                if (request.method == "GET") json(200, detailJson(4, status = "Delivered")) else json(201, response)
            }.use { client ->
                val sender = client.sender()
                sender.send(client.workspace, row) { true }
                val post = client.requests("/api/jobs/$JOB_ID/notes").single()
                assertEquals("POST", post.method)
                assertEquals("""{"noteId":"${row.id}","body":"Job checked"}""", post.body?.utf8())
                response = note.replace(MEMBER_A, MEMBER_B)
                val failed = runCatching { sender.send(client.workspace, row) { true } }.exceptionOrNull()
                assertTrue(failed is ProtocolFailure)
            }
        }

    @Test
    fun lostReplyAndIdCollisionReconcileOnlyExactMemberAndBody() =
        runTest {
            var recorded = ""
            JobsHarness { request ->
                if (request.method == "GET") {
                    json(200, detailJson(1).replace("\"notes\":[]", "\"notes\":[$recorded]"))
                } else {
                    recorded = note
                    json(409, """{"code":"Job.NoteIdTaken"}""")
                }
            }.use { client ->
                val sender = client.sender()
                sender.send(client.workspace, row) { true }
                sender.send(client.workspace, row) { true }
                for (mismatch in listOf(note.replace(MEMBER_A, MEMBER_B), note.replace("checked", "changed"))) {
                    recorded = mismatch
                    val error = runCatching { sender.send(client.workspace, row) { true } }.exceptionOrNull()
                    assertEquals("Job.NoteIdTaken", (error as ApiFailure).code)
                }
                assertEquals(1, client.requests("/api/jobs/$JOB_ID/notes").size)
            }
        }

    @Test
    fun revokedMechanicCannotSendAndReplacementMemberDoesNotEvenRead() =
        runTest {
            JobsHarness("Mechanic") { json(200, detailJson(2)) }.use { client ->
                val sender = client.sender()
                val denied = runCatching { sender.send(client.workspace, row) { true } }.exceptionOrNull()
                assertTrue((denied as ApiFailure).accessLost())
                val replacement = row.copy(memberId = MEMBER_B)
                val stale = runCatching { sender.send(client.workspace, replacement) { true } }.exceptionOrNull()
                assertTrue(stale is StaleScope)
                assertEquals(1, client.routes.requests.size)
                assertTrue(client.requests("/api/jobs/$JOB_ID/notes").isEmpty())
            }
        }

    @Test
    fun unauthorizedEvidenceRefreshesAndRevalidatesOnceBeforeImmediateKeyedRetry() =
        runTest {
            JobsHarness { request ->
                when (request.url.encodedPath) {
                    "/api/auth/refresh" -> json(200, sessionJson("a2", "r2", "s2"))
                    "/api/jobs/$JOB_ID" -> json(200, detailJson(1))
                    else -> if (request.headers["Authorization"] == "Bearer a1") empty(401) else json(201, note)
                }
            }.use { client ->
                val sender = client.sender()
                var checks = 0
                assertTrue(sender.send(client.workspace, row) { ++checks <= 2 })
                assertEquals(2, checks)
                assertEquals(2, client.requests("/api/jobs/$JOB_ID").size)
                assertEquals(2, client.requests("/api/jobs/$JOB_ID/notes").size)
                assertEquals(1, client.requests("/api/auth/refresh").size)
                val posts = client.requests("/api/jobs/$JOB_ID/notes")
                assertEquals(posts.first().body, posts.last().body)
            }
        }

    @Test
    fun multipartReplaysFrozenEvidenceAndRefusesMismatchedJob() =
        runTest {
            val photo = staged()
            var id = JOB_ID
            JobsHarness { request ->
                if (request.method == "GET") json(200, detailJson(3, status = "InProgress")) else json(200, photoJson(id))
            }.use { client ->
                val sender = client.sender()
                sender.send(client.workspace, photo) { true }
                id = OTHER_JOB
                val failure = runCatching { sender.send(client.workspace, photo) { true } }.exceptionOrNull()
                assertTrue(failure is ProtocolFailure)
                val puts = client.requests("/api/jobs/$JOB_ID/photos/${row.id}")
                assertEquals(2, puts.size)
                for (put in puts) {
                    assertEquals("PUT", put.method)
                    val parts = requireNotNull(put.body).utf8()
                    val names = listOf("photo", "preview", "sha256", "kind", "takenAt", "takenAtSource", "locationSource")
                    names.forEach { assertTrue(parts.contains("name=\"$it\"")) }
                    assertTrue(parts.contains("img") && parts.contains("thumb"))
                    assertFalse(parts.contains("latitude") || parts.contains("longitude") || parts.contains("locationAccuracyM"))
                }
            }
        }

    @Test
    fun repeatedUnauthorizedParksWithoutFurtherRotation() =
        runTest {
            JobsHarness { request ->
                when (request.url.encodedPath) {
                    "/api/auth/refresh" -> json(200, sessionJson("a2", "r2", "s2"))
                    "/api/jobs/$JOB_ID" -> json(200, detailJson(1))
                    else -> empty(401)
                }
            }.use { client ->
                val failure = runCatching { client.sender().send(client.workspace, row) { true } }.exceptionOrNull()
                assertEquals(OutboxState.BLOCKED, row.afterFailure(failure as ApiFailure, 1).state)
                assertEquals(1, client.requests("/api/auth/refresh").size)
                assertEquals(2, client.requests("/api/jobs/$JOB_ID/notes").size)
            }
        }

    @Test
    fun lostClaimSkipsSendAndReportsNoSuccess() =
        runTest {
            JobsHarness { json(200, detailJson(1)) }.use { client ->
                assertFalse(client.sender().send(client.workspace, row) { false })
                assertTrue(client.requests("/api/jobs/$JOB_ID/notes").isEmpty())
            }
        }

    @Test
    fun manualRetryBypassesLocalBackoffButHonoursEvenAShortServerCooldown() {
        val failedStorage = row.afterFailure(StorageFailure(), 10)
        assertEquals(OutboxState.WAITING, failedStorage.state)
        assertEquals(10_010L, failedStorage.nextRetryAtEpochMs)
        assertTrue(failedStorage.eligibleForRetry(11))
        val backoff = row.afterFailure(ApiFailure(429), 10)
        assertTrue(backoff.eligibleForRetry(11))
        val limited = row.afterFailure(ApiFailure(429, retryAt = Instant.ofEpochMilli(100)), 10)
        assertEquals(10_010L, limited.nextRetryAtEpochMs)
        assertEquals(100L, limited.serverRetryAtEpochMs)
        assertFalse(limited.eligibleForRetry(99))
        assertTrue(limited.eligibleForRetry(100))
    }

    @Test
    fun signedZerosMatchServerNormalizedCoordinates() =
        runTest {
            val photo = staged().copy(latitude = -0.0, longitude = -0.0, accuracyM = -0.0, locationSource = "File")
            val response =
                photoJson(JOB_ID).replace(
                    """"locationSource":"None"""",
                    """"locationSource":"File","latitude":0,"longitude":0,"locationAccuracyM":0""",
                )
            JobsHarness { request ->
                if (request.method == "GET") json(200, detailJson(1)) else json(201, response)
            }.use { client ->
                assertTrue(client.sender().send(client.workspace, photo) { true })
            }
        }

    @Test
    fun failedStartupNeverImmediatelyRestoresAgainAndOnlyFutureDeadlinesScheduleAlarms() {
        val now = Instant.parse("2026-12-18T12:00:00Z")
        for (retryAt in listOf(null, now.minusSeconds(1), now)) {
            val locked = SessionState.Locked(LockReason.Unavailable, retryAt)
            assertFalse(canAttemptRestore(SessionState.Restoring, locked, now))
            assertEquals(null, locked.futureDeadline(now))
            assertTrue(canAttemptRestore(locked, locked, now))
        }
        val later = now.plusSeconds(20)
        val pending = SessionState.Locked(LockReason.Unavailable, later)
        assertFalse(canAttemptRestore(pending, pending, now))
        assertEquals(later, pending.futureDeadline(now))
    }

    @Test
    fun completedJobKeepsUnsentUploadsForManualRetryWithoutTransmittingThem() =
        runTest {
            val photo = staged()
            var status = "WorkComplete"
            JobsHarness { request ->
                when (request.url.encodedPath) {
                    "/api/jobs/$JOB_ID" -> json(200, detailJson(5, status = status))
                    "/api/jobs/$JOB_ID/photos" -> json(200, "[]")
                    else -> json(201, photoJson(JOB_ID))
                }
            }.use { client ->
                val sender = client.sender()
                val failure = runCatching { sender.send(client.workspace, photo) { true } }.exceptionOrNull()
                val pending = photo.afterFailure(failure as ApiFailure, 1)
                assertEquals(OutboxState.FAILED, pending.state)
                assertTrue(pending.eligibleForRetry(2))
                assertEquals(photo.id, pending.id)
                val path = "/api/jobs/$JOB_ID/photos/${photo.id}"
                assertTrue(client.requests(path).isEmpty())
                status = "InProgress"
                assertTrue(sender.send(client.workspace, pending) { true })
                assertEquals(1, client.requests(path).size)
            }
        }

    @Test
    fun wakeUpsAndRestoresRespectRoomsNextDueTime() {
        assertEquals(0L, drainDelay(due = 900, now = 1_000, alarm = false))
        assertEquals(0L, drainDelay(due = 1_500, now = 1_000, alarm = true))
        assertEquals(500L, drainDelay(due = 1_500, now = 1_000, alarm = false))
        assertEquals(60_000L, drainDelay(due = 61_000, now = 1_000, alarm = true))
    }

    @Test
    fun terminalJobsRejectQueuedPhotosBeforeTransmissionButCanReconcileExistingIds() =
        runTest {
            val photo = staged()
            for (status in listOf("WorkComplete", "Delivered", "Cancelled")) {
                var saved = false
                JobsHarness { request ->
                    when (request.url.encodedPath) {
                        "/api/jobs/$JOB_ID" -> json(200, detailJson(5, status = status))
                        "/api/jobs/$JOB_ID/photos" -> json(200, if (saved) "[${photoJson(JOB_ID)}]" else "[]")
                        else -> json(200, photoJson(JOB_ID))
                    }
                }.use { client ->
                    val sender = client.sender()
                    val rejected = runCatching { sender.send(client.workspace, photo) { true } }.exceptionOrNull()
                    assertEquals("Job.Closed", (rejected as ApiFailure).code)
                    val path = "/api/jobs/$JOB_ID/photos/${photo.id}"
                    assertTrue(client.requests(path).isEmpty())
                    saved = true
                    assertTrue(sender.send(client.workspace, photo) { true })
                    assertEquals(1, client.requests(path).size)
                }
            }
        }

    private fun staged(): OutboxItem {
        val item =
            row.copy(
                itemType = OutboxType.PHOTO,
                noteBody = null,
                photoKind = "Outside",
                photoFilePath = "full.jpg",
                previewFilePath = "preview.jpg",
                takenAtIso = "2026-12-17T00:00:00Z",
                takenAtSource = "Device",
                locationSource = "None",
                width = 8,
                height = 6,
                bytes = 3,
                sha256Hex = "a".repeat(64),
            )
        files.full(item).writeText("img")
        files.preview(item).writeText("thumb")
        return item
    }

    private fun photoJson(job: String) =
        """
        {"id":"${row.id}","jobId":"$job","memberId":"$MEMBER_A","kind":"Outside","width":8,"height":6,"bytes":3,
        "takenAt":"2026-12-17T00:00:00Z","takenAtSource":"Device","locationSource":"None","uploadedAt":"2026-12-17T00:00:01Z",
        "phoneClockLooksWrong":false,"takenByName":"Asha","viewUrl":"https://test.invalid/a","previewUrl":"https://test.invalid/b",
        "linksExpireAt":"2026-12-17T00:10:00Z"}
        """.trimIndent()
}

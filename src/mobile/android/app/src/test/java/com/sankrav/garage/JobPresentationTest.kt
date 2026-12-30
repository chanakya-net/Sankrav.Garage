package com.sankrav.garage

import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.features.jobs.BookState
import com.sankrav.garage.features.jobs.DeadlineSection
import com.sankrav.garage.features.jobs.JobCounts
import com.sankrav.garage.features.jobs.StatusFilter
import com.sankrav.garage.features.jobs.counts
import com.sankrav.garage.features.jobs.deadlineSection
import com.sankrav.garage.features.photos.GalleryContent
import com.sankrav.garage.features.photos.Kind
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.time.LocalDate

internal class JobPresentationTest {
    private val midnight = Instant.parse("2026-12-17T18:30:00Z")
    private val zone = "Asia/Kolkata"
    private val job =
        JobSummaryDto(
            id = "job",
            jobNumber = "8",
            workStatus = JobWorkStatus.Open,
            revision = 1,
            customerName = "Patil",
            customerPhone = "",
            registrationNumber = "MH15QR9988",
            openedAt = midnight.minusSeconds(60),
            expectedHandover = LocalDate.parse("2026-12-17"),
        )

    @Test
    fun overviewCountsActiveJobsAndOverlappingPartsDelays() {
        val progress = job.copy(workStatus = JobWorkStatus.InProgress, delayReason = JobDelayReason.WaitingForParts)
        val complete = progress.copy(workStatus = JobWorkStatus.WorkComplete)
        val delivered = progress.copy(workStatus = JobWorkStatus.Delivered)
        val book = JobBookDto(zone, 4, listOf(job, progress, complete, delivered))
        assertEquals(JobCounts(2, 1, 1, 1), book.counts())
        assertEquals(listOf(job, progress), BookState().visibleJobs(book).jobs)
        assertEquals(listOf(progress), BookState(filter = StatusFilter.WaitingParts).visibleJobs(book).jobs)
        val handover = BookState(filter = StatusFilter.Only(JobWorkStatus.WorkComplete))
        assertEquals(listOf(complete), handover.visibleJobs(book).jobs)
        assertEquals(book, BookState(filter = StatusFilter.All).visibleJobs(book))
        assertEquals(JobCounts(0, 0, 0, 0), JobBookDto(zone, 4).counts())
    }

    @Test
    fun overviewNeverTreatsPartialListsAsWorkshopTotals() {
        val book = JobBookDto(zone, 4, listOf(job))
        val state = BookState(book = book)
        assertTrue(state.coversOverview(book))
        assertFalse(state.copy(mine = true).coversOverview(book))
        assertFalse(state.copy(search = "8").coversOverview(book))
        assertFalse(state.copy(filter = StatusFilter.Only(JobWorkStatus.Open)).coversOverview(book))
        assertFalse(state.copy(filter = StatusFilter.All).coversOverview(book.copy(jobs = List(JobBookDto.JOB_BOOK_CAP) { job })))
    }

    @Test
    fun partsFilterMatchesTheTileAcrossActiveStatuses() {
        val waiting = job.copy(delayReason = JobDelayReason.WaitingForParts)
        val progressing = waiting.copy(workStatus = JobWorkStatus.InProgress)
        val closed = waiting.copy(workStatus = JobWorkStatus.Cancelled)
        val book = JobBookDto(zone, 4, listOf(job, waiting, progressing, closed))
        val state = BookState(filter = StatusFilter.WaitingParts)
        assertEquals(listOf(waiting, progressing), state.visibleJobs(book).jobs)
        assertEquals(book.counts().waitingParts, state.visibleJobs(book).jobs.size)
    }

    @Test
    fun activeDeadlineChangesAtWorkshopMidnight() {
        assertEquals(DeadlineSection.Upcoming, deadlineSection(job, zone, midnight.minusSeconds(1)))
        assertEquals(DeadlineSection.Overdue, deadlineSection(job, zone, midnight))
        assertEquals(DeadlineSection.Undated, deadlineSection(job.copy(expectedHandover = null), zone, midnight))
    }

    @Test
    fun completedAndClosedJobsNeverEnterOverdue() {
        val cases =
            mapOf(
                JobWorkStatus.WorkComplete to DeadlineSection.Complete,
                JobWorkStatus.Cancelled to DeadlineSection.Cancelled,
                JobWorkStatus.Delivered to DeadlineSection.Delivered,
            )
        cases.forEach { (status, section) ->
            assertEquals(section, deadlineSection(job.copy(workStatus = status), zone, midnight))
        }
    }

    @Test
    fun galleryGroupsByCategoryAndPreservesServerOrder() {
        val outside =
            JobPhotoDto(
                "front",
                job.id,
                "Outside",
                100,
                100,
                128,
                midnight,
                "Device",
                locationSource = "None",
                uploadedAt = midnight,
                phoneClockLooksWrong = false,
                memberId = "staff",
                takenByName = "Staff",
                viewUrl = "",
                previewUrl = "",
                linksExpireAt = midnight.plusSeconds(60),
            )
        val saved = listOf(outside, outside.copy(id = "scratch", kind = "Damage"), outside.copy(id = "rear"))
        val queued = OutboxItem("left", "owner", "member", "job", OutboxType.PHOTO, OutboxState.WAITING, 0L, photoKind = "Outside")
        val failed = queued.copy(id = "front", state = OutboxState.FAILED)
        val blocked = queued.copy(id = "right", state = OutboxState.BLOCKED)
        val photos = GalleryContent.job(saved, listOf(queued, failed, blocked), "Asia/Kolkata")
        assertEquals(3, photos.guideKinds.count { it == "Outside" })
        assertTrue(failed in photos.pending)
        assertEquals(listOf("front", "rear"), photos.group(Kind.Outside).map { it.id })
        assertEquals(3, photos.kinds.size)
        assertTrue(photos.group(Kind.Other).isEmpty())
    }
}

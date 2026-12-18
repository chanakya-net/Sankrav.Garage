package com.sankrav.garage

import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.features.jobs.DeadlineSection
import com.sankrav.garage.features.jobs.deadlineSection
import com.sankrav.garage.features.photos.GalleryContent
import com.sankrav.garage.features.photos.Kind
import org.junit.Assert.assertEquals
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
    fun populatedGalleryPreservesServerOrderAndShowsFilterEvenWhenCategoryIsEmpty() {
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
        val photos = GalleryContent(saved, emptyList(), Kind.Outside)
        assertEquals(listOf("front", "rear"), photos.visible.map { it.id })
        assertEquals(3, photos.kinds.size)
        assertTrue(GalleryContent(saved, emptyList(), Kind.Other).showFilter)
    }
}

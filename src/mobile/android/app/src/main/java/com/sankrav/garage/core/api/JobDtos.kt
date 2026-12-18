package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import java.time.Instant
import java.time.LocalDate

@Serializable
internal data class JobIntakeDto(
    val odometerKm: Int? = null,
    val fuelLevel: Int? = null,
    val complaint: String? = null,
    val requestedWork: String? = null,
    val belongings: String? = null,
    val existingDamage: String? = null,
    val roughEstimatePaise: Long? = null,
)

@Serializable
internal data class JobAssigneeDto(
    val memberId: String,
    val displayName: String,
    val role: WorkshopRole,
)

@Serializable
internal data class JobNoteDto(
    val id: String,
    val body: String,
    val memberId: String,
    val authorName: String,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
)

@Serializable
internal data class JobSummaryDto(
    val id: String,
    val jobNumber: String,
    val mode: JobMode = JobMode.Standalone,
    val workStatus: JobWorkStatus,
    val delayReason: JobDelayReason = JobDelayReason.None,
    val revision: Int,
    val customerName: String,
    val customerPhone: String,
    val registrationNumber: String,
    val makeModel: String? = null,
    @Serializable(with = InstantSerializer::class)
    val openedAt: Instant,
    @Serializable(with = LocalDateSerializer::class)
    val expectedHandover: LocalDate? = null,
    val assignee: JobAssigneeDto? = null,
    val isAgeing: Boolean = false,
    val daysOpen: Int = 0,
)

/** Up to 200 visible jobs, without pagination. */
@Serializable
internal data class JobBookDto(
    val timeZone: String,
    val ageingAfterDays: Int,
    val jobs: List<JobSummaryDto> = emptyList(),
) {
    val atCap: Boolean
        get() = jobs.size >= JOB_BOOK_CAP

    companion object {
        const val JOB_BOOK_CAP = 200
    }
}

@Serializable
internal data class JobDetailDto(
    val id: String,
    val jobNumber: String,
    val mode: JobMode = JobMode.Standalone,
    val workStatus: JobWorkStatus,
    val delayReason: JobDelayReason = JobDelayReason.None,
    val revision: Int,
    val customerId: String,
    val vehicleId: String,
    val customerName: String,
    val customerPhone: String,
    val customerEmail: String? = null,
    val registrationNumber: String,
    val makeModel: String? = null,
    @Serializable(with = InstantSerializer::class)
    val openedAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val updatedAt: Instant,
    @Serializable(with = LocalDateSerializer::class)
    val expectedHandover: LocalDate? = null,
    val timeZone: String,
    val intake: JobIntakeDto = JobIntakeDto(),
    val assignee: JobAssigneeDto? = null,
    val previousOdometerKm: Int? = null,
    val notes: List<JobNoteDto> = emptyList(),
    val allowedStatuses: List<JobWorkStatus> = emptyList(),
)

@Serializable
internal data class JobFieldChangeDto(
    val field: String,
    val from: String? = null,
    val to: String? = null,
)

@Serializable
internal data class JobEventDto(
    val id: String,
    val kind: JobEventKind,
    val changes: List<JobFieldChangeDto> = emptyList(),
    val memberId: String? = null,
    val memberName: String? = null,
    @Serializable(with = InstantSerializer::class)
    val at: Instant,
)

/** The exact body of POST jobs. Frozen in the operation journal before the first send. */
@Serializable
internal data class OpenJobRequest(
    val requestKey: String,
    val customerId: String,
    val vehicleId: String,
    val intake: JobIntakeDto? = null,
    @Serializable(with = LocalDateSerializer::class)
    val expectedHandover: LocalDate? = null,
    val assigneeMemberId: String? = null,
)

@Serializable
internal class ChangeJobIntakeRequest(
    val expectedRevision: Int,
    val intake: JobIntakeDto,
    @Serializable(with = LocalDateSerializer::class)
    val expectedHandover: LocalDate? = null,
)

@Serializable
internal class ChangeJobStatusRequest(
    val expectedRevision: Int,
    val status: JobWorkStatus,
    val delayReason: JobDelayReason? = null,
)

/** Job Book query. Null [statuses] lists all visible jobs. */
internal data class JobFilter(
    val statuses: Set<JobWorkStatus>? = JobWorkStatus.ACTIVE,
    val assignedToMe: Boolean = false,
    val search: String = "",
)

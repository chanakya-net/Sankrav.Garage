package com.sankrav.garage.features.jobs

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.auth.Workspace

/** Sends job changes with the revision they were made on. One-shot: a failed write is never replayed here. */
internal class JobCommands(
    private val jobs: JobRepository,
) {
    suspend fun execute(
        workspace: Workspace,
        base: JobDetailDto,
        change: JobChange,
    ): JobDetailDto =
        when (change) {
            is JobChange.Intake -> {
                val values = change.onto(base)
                jobs.changeIntake(workspace, base.id, base.revision, values.toDto(), values.handover)
            }

            is JobChange.Status -> {
                jobs.changeStatus(workspace, base.id, base.revision, change.target)
            }

            is JobChange.Delay -> {
                jobs.changeStatus(workspace, base.id, base.revision, base.workStatus, change.reason)
            }

            is JobChange.Assignment -> {
                jobs.assign(workspace, base.id, base.revision, change.memberId)
            }
        }

    /** A revision conflict: someone saved this job after the person last saw it. */
    fun isConflict(failure: GarageFailure): Boolean =
        failure is ApiFailure && failure.status == HTTP_CONFLICT && (failure.code == REVISION_CONFLICT || failure.current != null)

    /** The record returned with the conflict, when it is this job; otherwise the caller reloads first. */
    fun currentOf(
        failure: GarageFailure,
        jobId: String,
    ): JobDetailDto? = (failure as? ApiFailure)?.currentAs<JobDetailDto>()?.takeIf { it.id == jobId }

    private companion object {
        const val HTTP_CONFLICT = 409
        const val REVISION_CONFLICT = "Job.RevisionConflict"
    }
}

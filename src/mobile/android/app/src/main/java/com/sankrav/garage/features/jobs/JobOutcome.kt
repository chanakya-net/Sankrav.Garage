package com.sankrav.garage.features.jobs

import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.auth.SessionEnded
import com.sankrav.garage.core.text.ErrorText

/** The result of one call: its value or a safe failure. Cancellation, including a stale workspace, propagates. */
internal sealed interface Outcome<out T> {
    data class Done<T>(
        val value: T,
    ) : Outcome<T>

    data class Failed(
        val failure: GarageFailure,
    ) : Outcome<Nothing>
}

internal suspend fun <T> attempt(block: suspend () -> T): Outcome<T> =
    try {
        Outcome.Done(block())
    } catch (failure: GarageFailure) {
        Outcome.Failed(failure)
    }

internal fun <T> Outcome<T>.toLoad(): Load<T> =
    when (this) {
        is Outcome.Done -> Load.Ready(value)
        is Outcome.Failed -> Load.Failed(problemOf(failure))
    }

internal fun problemOf(failure: GarageFailure): Problem =
    Problem(
        when (failure) {
            is NetworkFailure -> R.string.error_network_unreachable
            is ApiFailure -> ErrorText.forFailure(failure.code, failure.status)
            is SessionEnded -> R.string.error_session_expired
            else -> R.string.error_generic
        },
    )

/** The job no longer exists for this member: removed, reassigned away from a mechanic, or access withdrawn. */
internal fun lostAccess(failure: GarageFailure): Boolean =
    failure is ApiFailure &&
        (failure.code == "Job.NotFound" || failure.code == "Auth.Forbidden" || (failure.code == null && failure.status in 403..404))

/** The whole list was refused: the member can no longer see this workshop's jobs at all. */
internal fun listForbidden(failure: GarageFailure): Boolean = failure is ApiFailure && failure.status == HTTP_FORBIDDEN

/** The book without [jobId]: a revoked job leaves no row behind, whatever happens to the next reload. */
internal fun JobBookDto.without(jobId: String): JobBookDto = copy(jobs = jobs.filterNot { it.id == jobId })

/** The book with [job]'s row brought up to date from a fresher detail, so a change shows before the reload lands. */
internal fun JobBookDto.patched(job: JobDetailDto): JobBookDto =
    copy(
        jobs =
            jobs.map { row ->
                if (row.id != job.id || row.revision > job.revision) {
                    row
                } else {
                    row.copy(
                        workStatus = job.workStatus,
                        delayReason = job.delayReason,
                        revision = job.revision,
                        customerName = job.customerName,
                        customerPhone = job.customerPhone,
                        registrationNumber = job.registrationNumber,
                        makeModel = job.makeModel,
                        expectedHandover = job.expectedHandover,
                        assignee = job.assignee,
                    )
                }
            },
    )

private const val HTTP_FORBIDDEN = 403

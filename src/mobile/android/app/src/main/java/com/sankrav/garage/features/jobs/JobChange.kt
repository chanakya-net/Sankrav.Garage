package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.TextValue
import java.util.Locale

/** A change that names the revision the person was looking at. */
internal sealed interface JobChange {
    /** An intake edit: [original] when editing began, [mine] as saved. Only fields that differ are the person's. */
    data class Intake(
        val original: IntakeValues,
        val mine: IntakeValues,
    ) : JobChange {
        val fields: Set<IntakeField>
            get() = mine.changedFrom(original)

        /** The body to send on top of [job]: its current intake with only the edited fields replaced. */
        fun onto(job: JobDetailDto): IntakeValues = IntakeValues.of(job).overlay(mine, fields)
    }

    /** A status move. It leaves the delay reason out so another person's reason is never overwritten. */
    data class Status(
        val target: JobWorkStatus,
    ) : JobChange

    /** Only the delay reason, sent with the job's status as last reported so a retry never moves the job back. */
    data class Delay(
        val reason: JobDelayReason,
    ) : JobChange

    data class Assignment(
        val memberId: String?,
    ) : JobChange
}

/** Someone saved first. [original] is the job the change was made on, [current] the job on the server now. */
internal data class Conflict(
    val change: JobChange,
    val original: JobDetailDto,
    val current: JobDetailDto,
)

/** One compared field: label, the value before the edit, the person's value and the value saved now. */
internal data class ConflictLine(
    @param:StringRes val label: Int,
    val original: TextValue,
    val mine: TextValue,
    val theirs: TextValue,
)

/** Why "Apply mine again" cannot go ahead on [current], or null when it can. */
@StringRes
internal fun blockedReason(
    change: JobChange,
    current: JobDetailDto,
    desk: Boolean,
): Int? =
    when {
        // Reopening is the only change to completed work, and only for those the server lets move it back.
        current.workStatus == JobWorkStatus.WorkComplete &&
            (change != JobChange.Status(JobWorkStatus.InProgress) || JobWorkStatus.InProgress !in current.allowedStatuses) -> {
            R.string.job_completed_locked
        }

        current.workStatus.closed -> {
            R.string.error_job_closed
        }

        change is JobChange.Intake && !desk -> {
            R.string.error_auth_forbidden
        }

        change is JobChange.Assignment && !desk -> {
            R.string.error_auth_forbidden
        }

        change is JobChange.Status && change.target !in current.allowedStatuses -> {
            R.string.error_job_invalid_status_move
        }

        else -> {
            null
        }
    }

/** The edit already matches [current], so there is nothing left to send. */
internal fun alreadyApplied(
    change: JobChange,
    current: JobDetailDto,
): Boolean =
    when (change) {
        is JobChange.Intake -> change.onto(current) == IntakeValues.of(current)
        is JobChange.Status -> change.target == current.workStatus
        is JobChange.Delay -> change.reason == current.delayReason
        is JobChange.Assignment -> change.memberId == current.assignee?.memberId
    }

/** The rows of the three-way comparison: only the fields the person changed. */
internal fun conflictLines(
    conflict: Conflict,
    locale: Locale,
    assigneeName: (String?) -> TextValue,
): List<ConflictLine> {
    val before = conflict.original
    val now = conflict.current
    return when (val change = conflict.change) {
        is JobChange.Intake -> {
            val theirs = IntakeValues.of(now)
            change.fields.map { field ->
                ConflictLine(
                    field.label,
                    change.original.display(field, locale),
                    change.mine.display(field, locale),
                    theirs.display(field, locale),
                )
            }
        }

        is JobChange.Status -> {
            listOf(ConflictLine(R.string.jobs_fields_work_status, status(before.workStatus), status(change.target), status(now.workStatus)))
        }

        is JobChange.Delay -> {
            listOf(ConflictLine(R.string.jobs_fields_delay_reason, delay(before.delayReason), delay(change.reason), delay(now.delayReason)))
        }

        is JobChange.Assignment -> {
            listOf(
                ConflictLine(
                    R.string.jobs_fields_assignee,
                    assigneeName(before.assignee?.memberId),
                    assigneeName(change.memberId),
                    assigneeName(now.assignee?.memberId),
                ),
            )
        }
    }
}

internal fun status(value: JobWorkStatus): TextValue = TextValue.Resource(statusLabel(value))

internal fun delay(value: JobDelayReason): TextValue = TextValue.Resource(delayLabel(value))

@StringRes
internal fun statusLabel(value: JobWorkStatus): Int =
    when (value) {
        JobWorkStatus.Draft -> R.string.jobs_status_draft
        JobWorkStatus.Open -> R.string.jobs_status_open
        JobWorkStatus.InProgress -> R.string.jobs_status_in_progress
        JobWorkStatus.WorkComplete -> R.string.jobs_status_work_complete
        JobWorkStatus.Delivered -> R.string.jobs_status_delivered
        JobWorkStatus.Cancelled -> R.string.jobs_status_cancelled
        JobWorkStatus.Unknown -> R.string.jobs_history_unknown_field
    }

@StringRes
internal fun delayLabel(value: JobDelayReason): Int =
    when (value) {
        JobDelayReason.WaitingForApproval -> R.string.jobs_delay_waiting_for_approval
        JobDelayReason.WaitingForParts -> R.string.jobs_delay_waiting_for_parts
        JobDelayReason.None, JobDelayReason.Unknown -> R.string.jobs_delay_none
    }

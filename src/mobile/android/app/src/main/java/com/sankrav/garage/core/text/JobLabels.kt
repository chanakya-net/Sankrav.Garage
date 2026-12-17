package com.sankrav.garage.core.text

import androidx.annotation.StringRes
import com.sankrav.garage.R

/** Job work status as the server names it, with its label. Unknown server values stay unmapped (see [fromRaw]). */
internal enum class JobStatus(
    @param:StringRes val label: Int,
) {
    Draft(R.string.jobs_status_draft),
    Open(R.string.jobs_status_open),
    InProgress(R.string.jobs_status_in_progress),
    WorkComplete(R.string.jobs_status_work_complete),
    Delivered(R.string.jobs_status_delivered),
    Cancelled(R.string.jobs_status_cancelled),
    ;

    val isClosed: Boolean get() = this == Delivered || this == Cancelled

    companion object {
        fun fromRaw(raw: String?): JobStatus? = entries.firstOrNull { it.name == raw }
    }
}

/** Why a job is waiting, as the server names it. */
internal enum class DelayReason(
    @param:StringRes val label: Int,
) {
    None(R.string.jobs_delay_none),
    WaitingForApproval(R.string.jobs_delay_waiting_for_approval),
    WaitingForParts(R.string.jobs_delay_waiting_for_parts),
    ;

    companion object {
        fun fromRaw(raw: String?): DelayReason? = entries.firstOrNull { it.name == raw }
    }
}

/** Fuel gauge steps 0 (empty) to 8 (full). */
internal object FuelText {
    const val EMPTY = 0
    const val FULL = 8

    fun label(level: Int): TextValue.Resource =
        when (level) {
            EMPTY -> TextValue.Resource(R.string.intake_fuel_empty)
            FULL -> TextValue.Resource(R.string.intake_fuel_full)
            else -> step(level.toString())
        }

    fun step(step: String): TextValue.Resource = TextValue.Resource(R.string.intake_fuel_step, listOf(step))
}

package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import com.sankrav.garage.core.api.JobAssigneeDto
import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobEventDto
import com.sankrav.garage.core.api.JobFilter
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.WorkshopRole
import java.time.Instant

/** A failure ready to show as a compiled message. Server text never reaches the screen. */
internal data class Problem(
    @param:StringRes val message: Int,
)

/** Something that loads: not asked for yet, on its way, here, or failed. */
internal sealed interface Load<out T> {
    data object Idle : Load<Nothing>

    data object Loading : Load<Nothing>

    data class Ready<T>(
        val value: T,
    ) : Load<T>

    data class Failed(
        val problem: Problem,
    ) : Load<Nothing>
}

/** The Job Book status filter: the default active set, everything visible, or one status. */
internal sealed interface StatusFilter {
    val statuses: Set<JobWorkStatus>?

    data object Active : StatusFilter {
        override val statuses = JobWorkStatus.ACTIVE
    }

    data object WaitingParts : StatusFilter {
        override val statuses = JobWorkStatus.ACTIVE
    }

    data object All : StatusFilter {
        override val statuses: Set<JobWorkStatus>? = null
    }

    data class Only(
        val status: JobWorkStatus,
    ) : StatusFilter {
        override val statuses = setOf(status)
    }

    companion object {
        /** Keep the most common choices at the start of the horizontal strip. */
        val choices: List<StatusFilter> =
            listOf(Active, All) + JobWorkStatus.ACTIVE.map(::Only) + WaitingParts +
                JobWorkStatus.entries.filter { it !in JobWorkStatus.ACTIVE && it != JobWorkStatus.Unknown }.map(::Only)
    }
}

internal data class BookState(
    val filter: StatusFilter = StatusFilter.Active,
    val mine: Boolean = false,
    val search: String = "",
    val book: JobBookDto? = null,
    val overview: JobCounts? = null,
    val loadedQuery: JobFilter? = null,
    val loading: Boolean = false,
    /** A pull to refresh is running; the indicator shows only for the person's own pull. */
    val refreshing: Boolean = false,
    val problem: Problem? = null,
    /** The server's Retry-After for the list: searches and refreshes wait until it passes. */
    val retryAt: Instant? = null,
) {
    /** Keep the old book for the header, but never present it as a reply to a different query. */
    val matchingBook: JobBookDto?
        get() = book.takeIf { loadedQuery == query }

    fun coversOverview(reply: JobBookDto): Boolean =
        !mine && search.isBlank() && filter !is StatusFilter.Only && (filter != StatusFilter.All || !reply.atCap)

    /** The shared overview response includes completed jobs for the separate handover tile. */
    fun visibleJobs(source: JobBookDto): JobBookDto =
        when (filter) {
            StatusFilter.Active -> source.copy(jobs = source.jobs.filter { it.activeWork })
            StatusFilter.WaitingParts -> source.copy(jobs = source.jobs.filter { it.waitingForParts })
            is StatusFilter.Only -> source.copy(jobs = source.jobs.filter { it.workStatus == filter.status })
            StatusFilter.All -> source
        }

    val filtered: Boolean
        get() = filter != StatusFilter.Active || mine || search.isNotBlank()

    val query: JobFilter
        get() = JobFilter(filter.statuses, mine, search)
}

/** The sections of Job Detail in the order they appear. Only the ones that exist are shown. */
internal enum class JobTab {
    Intake,
    Photos,
    Work,
    Documents,
    Notes,
    History,
}

internal data class DetailState(
    val jobId: String,
    val job: JobDetailDto? = null,
    val canEditCustomer: Boolean = true,
    val loading: Boolean = false,
    /** A failed load when [job] is null, or a failed command shown above the actions. */
    val problem: Problem? = null,
    val history: Load<List<JobEventDto>> = Load.Idle,
    val edit: IntakeForm? = null,
    val conflict: Conflict? = null,
    val sending: Boolean = false,
    val tab: JobTab = JobTab.Intake,
)

internal enum class Sheet {
    Delay,
    Assign,
    ConfirmCancel,
}

/** A one-off message for the snackbar. [id] tells two identical messages apart. */
internal data class Notice(
    @param:StringRes val message: Int,
    val id: Long,
)

internal data class JobsState(
    /** The workspace epoch this state belongs to; null until the route binds a workspace. */
    val epoch: Long? = null,
    val role: WorkshopRole? = null,
    val book: BookState = BookState(),
    val detail: DetailState? = null,
    val sheet: Sheet? = null,
    val assignees: Load<List<JobAssigneeDto>> = Load.Idle,
    val notice: Notice? = null,
    /**
     * The server's Retry-After for job reads and commands. Status, delay, assignment and intake sends are refused
     * until it passes; detail, history and assignee reads wait it out.
     */
    val jobRetryAt: Instant? = null,
) {
    /** Owners, managers and advisers: open jobs, edit intake and assign. */
    val desk: Boolean
        get() = role == WorkshopRole.Owner || role == WorkshopRole.Manager || role == WorkshopRole.Adviser

    /** Only owners and managers see ageing, and only when the server flags a job. */
    val seesAgeing: Boolean get() = managerOrOwner

    val canReopen: Boolean get() = managerOrOwner

    private val managerOrOwner: Boolean
        get() = role == WorkshopRole.Owner || role == WorkshopRole.Manager

    val mechanic: Boolean
        get() = role == WorkshopRole.Mechanic

    val selectedId: String?
        get() = detail?.jobId
}

internal val JobsState.mayEditCustomer: Boolean
    get() = desk && detail?.canEditCustomer == true && !detail.sending && detail.job?.workStatus != JobWorkStatus.WorkComplete

internal fun JobsState.mayReopen(
    job: JobDetailDto,
    change: JobChange,
) = canReopen && job.workStatus == JobWorkStatus.WorkComplete &&
    change == JobChange.Status(JobWorkStatus.InProgress) && JobWorkStatus.InProgress in job.allowedStatuses

internal fun DetailState.forStatus(current: JobDetailDto): DetailState =
    if (current.workStatus.workLocked) copy(edit = null, conflict = null) else this

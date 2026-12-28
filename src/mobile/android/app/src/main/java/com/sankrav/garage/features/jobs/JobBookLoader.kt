package com.sankrav.garage.features.jobs

import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobFilter
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update

/**
 * The Job Book half of [JobsModel]: search, filters and list loading. The latest query wins, every request waits out
 * the server's Retry-After, and a job revoked after a request was made never returns with that request's reply.
 */
internal class JobBookLoader(
    private val jobs: JobRepository,
    private val state: MutableStateFlow<JobsState>,
    private val host: Host,
) {
    /** What the list needs from the model that owns the workspace and the open job. */
    interface Host {
        /** Runs [block] for the bound workspace, or does nothing when none is bound. */
        fun launch(block: suspend (Workspace) -> Unit): Job?

        fun current(ws: Workspace): Boolean

        /** A fresh list no longer contains the open job: ask the server whether it is still visible. */
        fun recheck(jobId: String)

        /** The whole list was refused: the open job goes too. */
        fun dropOpenJob()
    }

    private var listWork: Job? = null
    private var searchWork: Job? = null

    /** Lists requested so far; a reply is only as fresh as the request that asked for it. */
    private var lists = 0L
    private var totalsDue = false

    /** Jobs this member lost, with the last list request made before the loss: older replies must not bring them back. */
    private val revoked = mutableMapOf<String, Long>()

    fun search(text: String) {
        val value = text.take(JobRepository.SEARCH_LIMIT)
        if (value == state.value.book.search) return
        state.update { it.copy(book = it.book.copy(search = value, loading = true, problem = null)) }
        searchWork?.cancel()
        searchWork =
            host.launch {
                if (value.isNotBlank()) delay(SEARCH_DEBOUNCE_MS)
                load(refreshTotals = false)
            }
    }

    fun setFilter(filter: StatusFilter) {
        state.update { it.copy(book = it.book.copy(filter = filter), sheet = null) }
        load(refreshTotals = false)
    }

    /** My jobs only. Mechanics already see only their own jobs, so the filter does not exist for them. */
    fun toggleMine() {
        if (state.value.mechanic) return
        state.update { it.copy(book = it.book.copy(mine = !it.book.mine)) }
        load(refreshTotals = false)
    }

    fun clearFilters() {
        searchWork?.cancel()
        state.update { it.copy(book = it.book.copy(filter = StatusFilter.Active, mine = false, search = "")) }
        load(refreshTotals = false)
    }

    /** Loads the active query, keeping the rows on screen. A server cooldown is waited out before anything is sent. */
    fun load(
        user: Boolean = false,
        refreshTotals: Boolean = true,
    ) {
        totalsDue = totalsDue || refreshTotals
        listWork?.cancel()
        val query = state.value.book.query
        val request = ++lists
        state.update { it.copy(book = it.book.copy(loading = true, refreshing = user, problem = null)) }
        listWork =
            host.launch { ws ->
                waitFor(state.value.book.retryAt)
                val outcome = attempt { jobs.list(ws, query) }
                if (!currentRequest(ws, query, request)) return@launch
                when (outcome) {
                    is Outcome.Done -> acceptList(ws, outcome.value, request)
                    is Outcome.Failed -> failed(outcome.failure)
                }
            }
    }

    private fun currentRequest(
        ws: Workspace,
        query: JobFilter,
        request: Long,
    ) = host.current(ws) && request == lists && state.value.book.query == query

    /** [jobId] was lost now: no reply to a list requested up to this moment may show it again. */
    fun revoke(jobId: String) {
        revoked[jobId] = lists
    }

    /** Drops everything for a new or ended workspace. */
    fun clear() {
        listWork?.cancel()
        searchWork?.cancel()
        revoked.clear()
        totalsDue = false
    }

    /** Reuse complete replies. A filtered refresh or mutation also needs fresh active counts.
     * Keep the pending refresh across cancelled loads without doubling every search request.
     */
    private suspend fun acceptList(
        ws: Workspace,
        reply: JobBookDto,
        request: Long,
    ) {
        val current = state.value.book
        val covered = current.coversOverview(reply)
        val hidden = revoked.filterValues { it >= request }.keys
        revoked.values.removeAll { it < request }
        val book = reply.copy(jobs = reply.jobs.filterNot { it.id in hidden })
        val counts = if (covered) book.takeUnless { reply.atCap }?.counts() else current.overview
        if (covered) totalsDue = false
        val next = current.copy(book = book, loadedQuery = current.query, overview = counts, loading = false, refreshing = false)
        state.update { it.copy(book = next.copy(problem = null, retryAt = null)) }
        recheckOpenJob(book)
        // A capped active list also satisfies the refresh. Ordinary filter changes never refetch it.
        if (totalsDue && currentRequest(ws, current.query, request)) refreshOverview(ws, current.query, request)
    }

    private suspend fun refreshOverview(
        ws: Workspace,
        query: JobFilter,
        request: Long,
    ) {
        val totals = attempt { jobs.list(ws, JobFilter()) }
        if (!currentRequest(ws, query, request)) return
        when (totals) {
            is Outcome.Done -> {
                totalsDue = false
                val overview = totals.value.takeUnless { it.atCap }?.counts()
                state.update { it.copy(book = it.book.copy(overview = overview)) }
            }

            is Outcome.Failed -> {
                failed(totals.failure)
            }
        }
    }

    private fun recheckOpenJob(book: JobBookDto) {
        // A fresh list without the open job may mean access was withdrawn: ask the server rather than keep showing it.
        val open = state.value.detail
        if (open?.job != null && !open.loading && book.jobs.none { it.id == open.jobId }) host.recheck(open.jobId)
    }

    private fun failed(failure: GarageFailure) {
        if (listForbidden(failure)) {
            totalsDue = true
            host.dropOpenJob()
            state.update {
                it.copy(
                    book = it.book.copy(book = null, overview = null, loading = false, refreshing = false, problem = problemOf(failure)),
                )
            }
            return
        }
        // Offline, failing or rate limited: the last list stays with a notice; revoked rows were already removed.
        state.update {
            it.copy(
                book = it.book.copy(loading = false, refreshing = false, problem = problemOf(failure), retryAt = retryAtOf(failure)),
            )
        }
    }

    companion object {
        const val SEARCH_DEBOUNCE_MS = 300L
    }
}

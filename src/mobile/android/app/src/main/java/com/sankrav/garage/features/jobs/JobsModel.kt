package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/**
 * Owns the Job Book, the open job and their edits above the adaptive layout, so folding, rotation and locale changes
 * never reload destructively, submit or lose an edit. Every reply is checked against the workspace epoch and the job
 * it was asked for before it may change what is shown.
 */
internal class JobsModel(
    private val jobs: JobRepository,
    customers: CustomerRepository,
    private val clearTabs: () -> Unit = {},
    private val blockItems: (Workspace, String) -> Unit = { _, _ -> },
    reloadWork: () -> Unit = {},
) : ViewModel() {
    private val mutable = MutableStateFlow(JobsState())
    val state: StateFlow<JobsState> = mutable.asStateFlow()
    private val commands = JobCommands(jobs)
    val messages = JobMessages(jobs, viewModelScope) { retryHistory() }
    val customer =
        JobCustomer(customers, viewModelScope) {
            mutable.update { it.copy(notice = notice(R.string.intake_customer_saved)) }
            refreshJob()
            reloadWork()
            messages.customerChanged()
        }
    private var workspace: Workspace? = null
    private val book =
        JobBookLoader(
            jobs,
            mutable,
            object : JobBookLoader.Host {
                override fun launch(block: suspend (Workspace) -> Unit) = this@JobsModel.launch(block)

                override fun current(ws: Workspace) = this@JobsModel.current(ws)

                override fun recheck(jobId: String) = loadDetail(jobId)

                override fun dropOpenJob() {
                    state.value.selectedId?.let { id -> workspace?.let { blockItems(it, id) } }
                    cancelDetail()
                    mutable.update { it.copy(detail = null, sheet = null) }
                }
            },
        )
    private var detailWork: Job? = null
    private var historyWork: Job? = null
    private var commandWork: Job? = null
    private var assigneeWork: Job? = null
    private var notices = 0L

    /** Opens a job from another destination, such as a finished intake. */
    fun openJob(jobId: String) {
        check(jobId.isNotBlank())
        if (state.value.selectedId == jobId) refreshJob() else select(jobId)
        // The job may be new (a finished intake): refresh the active query so going back shows it when it matches.
        book.load()
    }

    /** Drops every trace of the previous workspace. The shell calls this whenever the epoch changes. */
    fun reset() {
        cancelAll()
        workspace = null
        mutable.value = JobsState()
    }

    /** Called by the route with the active workspace. A new epoch starts from nothing. */
    fun bind(next: Workspace) {
        if (workspace?.epoch == next.epoch && state.value.epoch == next.epoch) return
        // A job opened before the first bind (a notification tap or restored intake on a cold start) keeps its tab.
        val pending = state.value.detail?.takeIf { workspace == null }
        if (workspace != null) cancelAll()
        workspace = next
        mutable.value =
            JobsState(
                epoch = next.epoch,
                role = next.role,
                detail = pending?.let { DetailState(it.jobId, loading = true, history = Load.Loading, tab = it.tab) },
            )
        book.load()
        pending?.jobId?.let(::loadJob)
    }

    fun search(text: String) = book.search(text)

    fun setFilter(filter: StatusFilter) = book.setFilter(filter)

    /** My jobs only. Mechanics already see only their own jobs, so the filter does not exist for them. */
    fun toggleMine() = book.toggleMine()

    fun clearFilters() = book.clearFilters()

    /** Pull to refresh. A failure keeps the list on screen with a notice; a server cooldown is waited out. */
    fun refresh() = book.load(user = true)

    fun select(jobId: String) {
        if (state.value.selectedId == jobId) return
        cancelDetail()
        mutable.update { it.copy(detail = DetailState(jobId, loading = true, history = Load.Loading), sheet = listSheet(it.sheet)) }
        if (workspace != null) loadJob(jobId)
    }

    fun closeJob() {
        cancelDetail()
        mutable.update { it.copy(detail = null, sheet = listSheet(it.sheet)) }
    }

    /** Reloads the open job and its history, for example after a tab supplied by another feature changed it. */
    fun refreshJob() {
        state.value.selectedId?.let(::loadJob)
    }

    fun lockCompleted(job: JobDetailDto) = record(job) { it.copy(job = job) }

    fun applyCurrent(job: JobDetailDto) {
        if (state.value.selectedId != job.id) return
        detailWork?.cancel()
        record(job) { it.copy(job = job, loading = false, problem = null) }
        loadHistory(job.id)
    }

    fun retryHistory() {
        state.value.selectedId?.let(::loadHistory)
    }

    fun selectTab(tab: JobTab) = updateDetail(state.value.selectedId) { it.copy(tab = tab) }

    fun openSheet(sheet: Sheet) {
        if (sheet == Sheet.Assign) return openAssign()
        mutable.update { it.copy(sheet = sheet) }
    }

    fun closeSheet() = mutable.update { it.copy(sheet = null) }

    fun noticeShown(id: Long) = mutable.update { if (it.notice?.id == id) it.copy(notice = null) else it }

    /** A status move from allowedStatuses. Cancelling asks first. Delivery is never a status move. */
    fun moveStatus(target: JobWorkStatus) {
        val job = state.value.detail?.job ?: return
        if (target !in statusMoves(job, state.value.canReopen)) return
        if (target == JobWorkStatus.Cancelled) return mutable.update { it.copy(sheet = Sheet.ConfirmCancel) }
        submit(JobChange.Status(target))
    }

    fun confirmCancel() {
        closeSheet()
        submit(JobChange.Status(JobWorkStatus.Cancelled))
    }

    fun setDelay(reason: JobDelayReason) {
        closeSheet()
        val job = state.value.detail?.job ?: return
        if (reason != job.delayReason) submit(JobChange.Delay(reason))
    }

    fun assign(memberId: String?) {
        closeSheet()
        val job = state.value.detail?.job ?: return
        if (state.value.desk && memberId != job.assignee?.memberId) submit(JobChange.Assignment(memberId))
    }

    fun loadAssignees() {
        assigneeWork?.cancel()
        mutable.update { it.copy(assignees = Load.Loading) }
        assigneeWork =
            launch { ws ->
                waitFor(state.value.jobRetryAt)
                val outcome = attempt { jobs.assignees(ws) }
                if (!current(ws)) return@launch
                (outcome as? Outcome.Failed)?.let { hold(it.failure) }
                mutable.update { it.copy(assignees = outcome.toLoad()) }
            }
    }

    fun customerPermission(
        jobId: String,
        allowed: Boolean,
    ) {
        if (!allowed && state.value.selectedId == jobId) customer.clear()
        updateDetail(jobId) { it.copy(canEditCustomer = allowed) }
    }

    fun editCustomer() {
        val ws = workspace ?: return
        val job = state.value.detail?.job ?: return
        if (!state.value.mayEditCustomer) return
        updateDetail(job.id) { it.copy(problem = null) }
        customer.open(ws, job) { error -> updateDetail(job.id) { it.copy(problem = error) } }
    }

    fun startEdit() {
        val detail = state.value.detail ?: return
        val job = detail.job ?: return
        if (!state.value.desk || job.workStatus.workLocked || detail.edit != null) return
        updateDetail(detail.jobId) { it.copy(edit = IntakeForm.of(IntakeValues.of(job)), problem = null) }
    }

    fun editIntake(form: IntakeForm) =
        updateDetail(state.value.selectedId) { detail ->
            val current = detail.edit
            if (current == null || detail.sending) detail else detail.copy(edit = form.copy(original = current.original))
        }

    fun cancelEdit() = updateDetail(state.value.selectedId) { if (it.sending) it else it.copy(edit = null, problem = null) }

    fun saveIntake() {
        val form = state.value.detail?.edit ?: return
        val mine = form.values() ?: return
        val change = JobChange.Intake(form.original, mine)
        if (change.fields.isEmpty()) cancelEdit() else submit(change)
    }

    /** Adopts the version saved now and drops the person's unsaved change. */
    fun keepTheirs() {
        val detail = state.value.detail ?: return
        val conflict = detail.conflict ?: return
        updateDetail(detail.jobId) { it.copy(job = conflict.current, conflict = null, edit = null) }
        loadHistory(detail.jobId)
    }

    /**
     * Re-applies only the fields the person changed on top of the latest record, after checking the change is still
     * allowed, and sends it with the latest revision. Another conflict opens the comparison again.
     */
    fun applyMine() {
        val detail = state.value.detail ?: return
        val conflict = detail.conflict ?: return
        val current = conflict.current
        updateDetail(detail.jobId) { it.copy(job = current, conflict = null) }
        val blocked = blockedReason(conflict.change, current, state.value.desk)
        when {
            blocked != null -> finishConflict(detail.jobId, Problem(blocked))
            alreadyApplied(conflict.change, current) -> finishConflict(detail.jobId, null)
            else -> send(conflict.change, current, conflict.original)
        }
    }

    /** Closing the comparison keeps an intake edit open on top of the latest record; other changes are dropped. */
    fun dismissConflict() {
        val detail = state.value.detail ?: return
        val conflict = detail.conflict ?: return
        val change = conflict.change
        if (change !is JobChange.Intake || conflict.current.workStatus.workLocked) return keepTheirs()
        val latest = IntakeValues.of(conflict.current)
        val form = IntakeForm.of(change.onto(conflict.current), original = latest)
        updateDetail(detail.jobId) { it.copy(job = conflict.current, conflict = null, edit = form) }
        loadHistory(detail.jobId)
    }

    private fun openAssign() {
        if (!state.value.desk) return
        mutable.update { it.copy(sheet = Sheet.Assign) }
        if (state.value.assignees !is Load.Ready) loadAssignees()
    }

    private fun finishConflict(
        jobId: String,
        problem: Problem?,
    ) {
        updateDetail(jobId) { it.copy(edit = null, problem = problem) }
        loadHistory(jobId)
    }

    private fun submit(change: JobChange) {
        val job = state.value.detail?.job ?: return
        send(change, job, job)
    }

    private fun send(
        change: JobChange,
        base: JobDetailDto,
        original: JobDetailDto,
    ) {
        if (base.workStatus.workLocked && !state.value.mayReopen(base, change)) return
        // Inside the server's Retry-After nothing is sent; the actions show the countdown instead.
        if (state.value.detail?.sending != false || coolingDown(state.value.jobRetryAt)) return
        val jobId = base.id
        updateDetail(jobId) { it.copy(sending = true, problem = null) }
        commandWork =
            launch { ws ->
                val outcome = attempt { commands.execute(ws, base, change) }
                if (!current(ws)) return@launch
                when (outcome) {
                    is Outcome.Done -> saved(jobId, outcome.value, change)
                    is Outcome.Failed -> failed(ws, jobId, Conflict(change, original, base), outcome.failure)
                }
            }
    }

    private fun saved(
        jobId: String,
        job: JobDetailDto,
        change: JobChange,
    ) {
        record(job) {
            val keepEdit = change !is JobChange.Intake && !job.workStatus.workLocked
            it.copy(job = job, sending = false, conflict = null, edit = it.edit.takeIf { keepEdit })
        }
        mutable.update { it.copy(notice = notice(R.string.jobs_detail_saved)) }
        loadHistory(jobId)
        book.load()
    }

    private suspend fun failed(
        ws: Workspace,
        jobId: String,
        attempt: Conflict,
        failure: GarageFailure,
    ) {
        when {
            commands.isConflict(failure) -> {
                val current = commands.currentOf(failure, jobId) ?: reloadForConflict(ws, jobId) ?: return
                updateDetail(jobId) { it.copy(sending = false, conflict = attempt.copy(current = current)) }
            }

            lostAccess(failure) -> {
                loseAccess(jobId)
            }

            else -> {
                hold(failure)
                updateDetail(jobId) { it.copy(sending = false, problem = problemOf(failure)) }
            }
        }
    }

    /** The conflict reply carried no usable record, so fetch it before comparing. */
    private suspend fun reloadForConflict(
        ws: Workspace,
        jobId: String,
    ): JobDetailDto? {
        val outcome = attempt { jobs.get(ws, jobId) }
        if (!current(ws)) return null
        return when (outcome) {
            is Outcome.Done -> {
                outcome.value.takeIf { it.id == jobId }
            }

            is Outcome.Failed -> {
                if (lostAccess(outcome.failure)) {
                    loseAccess(jobId)
                } else {
                    updateDetail(jobId) { it.copy(sending = false, problem = problemOf(outcome.failure)) }
                }
                null
            }
        }
    }

    private fun loadJob(jobId: String) {
        loadDetail(jobId)
        loadHistory(jobId)
    }

    private fun loadDetail(jobId: String) {
        detailWork?.cancel()
        updateDetail(jobId) { it.copy(loading = true) }
        detailWork =
            launch { ws ->
                waitFor(state.value.jobRetryAt)
                val outcome = attempt { jobs.get(ws, jobId) }
                if (!current(ws)) return@launch
                (outcome as? Outcome.Failed)?.let { hold(it.failure) }
                when {
                    outcome is Outcome.Done && outcome.value.id == jobId -> {
                        record(outcome.value) { it.copy(job = outcome.value, loading = false, problem = null) }
                    }

                    outcome is Outcome.Failed && lostAccess(outcome.failure) -> {
                        loseAccess(jobId)
                    }

                    else -> {
                        val problem = (outcome as? Outcome.Failed)?.let { problemOf(it.failure) } ?: Problem(R.string.error_generic)
                        updateDetail(jobId) { it.copy(loading = false, problem = problem) }
                    }
                }
            }
    }

    private fun loadHistory(jobId: String) {
        historyWork?.cancel()
        updateDetail(jobId) { it.copy(history = it.history.takeIf { history -> history is Load.Ready } ?: Load.Loading) }
        historyWork =
            launch { ws ->
                waitFor(state.value.jobRetryAt)
                val outcome = attempt { jobs.history(ws, jobId) }
                if (!current(ws)) return@launch
                (outcome as? Outcome.Failed)?.let { hold(it.failure) }
                if (outcome is Outcome.Failed && lostAccess(outcome.failure)) return@launch loseAccess(jobId)
                updateDetail(jobId) { it.copy(history = outcome.toLoad()) }
            }
    }

    /**
     * The job is gone or no longer visible to this member. Its row and any open detail go at once, before any reload,
     * and no reply to a list requested before now may bring it back. Then the list is refreshed.
     */
    fun loseAccess(
        jobId: String,
        fromQueue: Boolean = false,
    ) {
        if (!fromQueue) workspace?.let { blockItems(it, jobId) }
        book.revoke(jobId)
        val open = state.value.selectedId == jobId
        if (open) cancelDetail()
        mutable.update { s ->
            s.copy(
                book = s.book.copy(book = s.book.book?.without(jobId)),
                detail = s.detail.takeUnless { open },
                sheet = if (open) listSheet(s.sheet) else s.sheet,
                notice = if (open) notice(R.string.jobs_access_lost) else s.notice,
            )
        }
        book.load()
    }

    /** The server asked for a pause (Retry-After): job reads wait and job commands are refused until it passes. */
    private fun hold(failure: GarageFailure) {
        val until = retryAtOf(failure) ?: return
        mutable.update { it.copy(jobRetryAt = until) }
    }

    /** Puts a fresher [job] into the open detail and its Job Book row in one step, so they never disagree. */
    private fun record(
        job: JobDetailDto,
        block: (DetailState) -> DetailState,
    ) = mutable.update { s ->
        val active = s.detail?.jobId == job.id
        val locked = active && job.workStatus.workLocked
        if (active && (s.detail.job?.revision ?: 0) > job.revision) return@update s
        s.copy(
            sheet = if (locked) listSheet(s.sheet) else s.sheet,
            detail = s.detail?.let { if (active) block(it).forStatus(job) else it },
            book = s.book.copy(book = s.book.book?.patched(job)),
        )
    }

    private fun updateDetail(
        jobId: String?,
        block: (DetailState) -> DetailState,
    ) = mutable.update { s ->
        val detail = s.detail
        if (detail == null || detail.jobId != jobId) s else s.copy(detail = block(detail))
    }

    private fun launch(block: suspend (Workspace) -> Unit): Job? {
        val ws = workspace ?: return null
        return viewModelScope.launch { block(ws) }
    }

    private fun current(ws: Workspace) = workspace?.epoch == ws.epoch

    private fun notice(
        @StringRes message: Int,
    ) = Notice(message, ++notices)

    private fun listSheet(sheet: Sheet?) = sheet.takeIf { it == Sheet.StatusFilter }

    private fun cancelDetail() {
        customer.clear()
        messages.clear()
        clearTabs()
        detailWork?.cancel()
        historyWork?.cancel()
        commandWork?.cancel()
    }

    private fun cancelAll() {
        cancelDetail()
        book.clear()
        assigneeWork?.cancel()
    }

    companion object {
        const val SEARCH_DEBOUNCE_MS = JobBookLoader.SEARCH_DEBOUNCE_MS
    }
}

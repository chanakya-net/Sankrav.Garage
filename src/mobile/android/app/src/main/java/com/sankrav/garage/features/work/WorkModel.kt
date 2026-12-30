package com.sankrav.garage.features.work

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.db.Submission
import com.sankrav.garage.core.favourites.FavouriteModel
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobWorkDto
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkCommand
import com.sankrav.garage.core.work.WorkCommands
import com.sankrav.garage.core.work.WorkDraft
import com.sankrav.garage.core.work.WorkRepository
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.core.work.canCorrectUsage
import com.sankrav.garage.core.work.canRecordUsage
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import java.time.Instant

internal class WorkHost(
    val refresh: () -> Unit,
    val applyDetail: (JobDetailDto) -> Unit,
    val lost: () -> Unit,
    val editCustomer: () -> Unit = {},
)

internal data class WorkState(
    val rules: WorkRules? = null,
    val draft: WorkDraft? = null,
    val error: Int? = null,
    val notice: Int? = null,
    val busy: Boolean = false,
    val stale: Boolean = true,
    val review: Boolean = false,
    val unconfirmed: Boolean = false,
    val blocked: Set<String> = emptySet(),
    val pending: List<PendingOperation> = emptyList(),
    val retryAt: Instant? = null,
    val awaitingDelivery: Boolean = false,
) {
    val cooling get() = retryAt != null
    val writeable get() = !busy && !stale && !review && !cooling && pending.isEmpty()
}

/** A single job at a time. Only an operator can start a write or replay a frozen command. */
internal class WorkModel(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val journal: OperationJournal,
) : ViewModel() {
    val favourites = FavouriteModel(api, session, viewModelScope)
    var state by mutableStateOf(WorkState())
        private set
    private var repository: WorkRepository? = null
    private var host: WorkHost? = null
    private var task: Job? = null
    private var cooldown: Job? = null
    private var detailRevision = -1
    private var completedRevision: Int? = null
    private var refreshPending = false
    private var readFailed = false

    fun reset() {
        task?.cancel()
        cooldown?.cancel()
        favourites.reset()
        detailRevision = -1
        completedRevision = null
        refreshPending = false
        readFailed = false
        repository = null
        host = null
        state = WorkState()
    }

    fun matches(
        workspace: Workspace,
        job: JobDetailDto,
    ) = repository?.workspace?.epoch == workspace.epoch && repository?.jobId == job.id

    fun bind(
        workspace: Workspace,
        job: JobDetailDto,
        callbacks: WorkHost,
    ) {
        if (!matches(workspace, job)) {
            reset()
            repository = WorkRepository(api, session, journal, workspace, job.id)
            favourites.bind(workspace)
        }
        host = callbacks
        if (job.revision <= maxOf(detailRevision, state.rules?.work?.revision ?: -1)) return
        detailRevision = job.revision
        state = state.copy(stale = true)
        if (job.workStatus.workLocked) {
            if (job.workStatus == JobWorkStatus.WorkComplete) completedRevision = job.revision
            // A newer detail may arrive while an older work read is still in flight. Retire the editor immediately.
            state = state.copy(rules = null, draft = state.draft as? ForgetDraft, stale = true, review = false)
        }
        // Let an active command finish. Several newer detail responses need only one follow-up read.
        if (state.busy || state.cooling) refreshPending = true else resume()
    }

    /** A customer email saved from Documents leaves the job revision unchanged; read the contact flags again. */
    fun contactsChanged() {
        val repo = repository ?: return
        if (!current(repo)) return
        if (state.busy || state.cooling) refreshPending = true else resume()
    }

    fun editCustomer() {
        val repo = repository ?: return
        if (current(repo) && !state.busy && !state.stale && state.rules?.canEditCustomer == true) host?.editCustomer?.invoke()
    }

    private fun current(repo: WorkRepository) =
        repository === repo && (session.state.value as? SessionState.Active)?.workspace?.epoch == repo.workspace.epoch

    fun edit(draft: WorkDraft?) {
        if (state.busy) return
        val rules = state.rules
        if (rules?.completed == true && draft != null && draft !is ForgetDraft) {
            if (draft !is FinishDraft || !draft.valid(rules)) return
        }
        state = state.copy(draft = draft, notice = null)
    }

    fun dismiss() {
        if (state.busy) return
        val editor = state.draft as? ItemEditor
        val parent = editor?.takeIf { it.picking && !state.review }?.copy(picking = false)
        val error = state.error.takeUnless { state.review }
        state = state.copy(draft = parent, review = false, unconfirmed = false, notice = null, error = error)
    }

    fun reviewed(keepMine: Boolean) {
        if (!state.review || state.stale || state.busy) return
        val d = state.draft
        val rules = state.rules ?: return
        val draft =
            when {
                !keepMine -> {
                    null
                }

                d is ItemEditor && d.lineId != null -> {
                    val line = rules.work.lines.firstOrNull { it.id == d.lineId } ?: return
                    val now = ItemDraft.line(line, rules.setPrices)
                    d.copy(item = d.item.rebase(d.original, now), original = now)
                }

                else -> {
                    d
                }
            }
        // Applying my change returns to the item form, never to the favourite picker that preceded it.
        val form = (draft as? ItemEditor)?.copy(picking = false) ?: draft
        state = state.copy(review = false, unconfirmed = false, draft = form, error = null)
    }

    /** Background refreshes preserve the last command result. Only an explicit refresh dismisses it. */
    fun resume() {
        runTask { fetch(it) }
    }

    fun reload() {
        runTask { repo ->
            state = state.copy(error = null, notice = null, blocked = emptySet())
            fetch(repo)
        }
    }

    fun save(language: String) {
        val draft = state.draft ?: return
        if (draft is ForgetDraft) {
            if (state.pending.none { it.id == draft.key }) return
            runTask { repo ->
                repo.forget(draft.key)
                if (current(repo)) {
                    state = state.copy(draft = null, error = null, pending = state.pending.filterNot { it.id == draft.key })
                }
            }
        } else {
            issue { it.save(draft, language) }
        }
    }

    fun estimate(language: String) = issue { it.estimate(language) }

    fun email() = issue { it.email() }

    fun request(
        id: String,
        cancel: Boolean,
    ) = issue { it.request(id, cancel) }

    fun retry(key: String) {
        val saved = state.pending.singleOrNull { it.id == key } ?: return
        if (!saved.readable || saved.state == OperationState.Rejected) return
        issue(retry = true) { it.retry(saved) }
    }

    private fun canIssue(retry: Boolean) = !state.stale && !state.review && (retry || state.writeable)

    private fun issue(
        retry: Boolean = false,
        build: (WorkCommands) -> WorkCommand?,
    ) {
        val rules = state.rules ?: return
        if (!canIssue(retry)) return
        val command = build(WorkCommands(rules, favourites.items)) ?: return
        runTask { repo ->
            state = state.copy(notice = null, error = null, blocked = emptySet(), unconfirmed = false, stale = true)
            try {
                val result = repo.execute(command, retry)
                if (!current(repo)) return@runTask
                received(repo, result, command)
            } catch (failure: GarageFailure) {
                if (!current(repo) || lost(failure)) return@runTask
                if (!needsReconciliation(repo, failure, command)) return@runTask
            }
            if (current(repo) && !state.cooling) refreshAfterCommand(repo)
        }
    }

    /** Successful writes return the complete projection. Re-read only when the outcome or current revision is unknown. */
    private suspend fun refreshAfterCommand(repo: WorkRepository) {
        host?.refresh?.invoke()
        if (current(repo) && state.stale) fetch(repo)
    }

    private fun received(
        repo: WorkRepository,
        result: Submission<JobWorkDto>,
        command: WorkCommand,
    ) {
        when (result) {
            is Submission.Confirmed -> {
                state =
                    state.copy(
                        draft = null,
                        notice = command.notice,
                        pending = state.pending.filterNot { it.id == command.operation?.id },
                        stale = false,
                    )
                if (result.value.revision < detailRevision && refreshPending) {
                    state = state.copy(stale = true)
                } else {
                    apply(result.value, repo)
                    refreshPending = false
                }
            }

            is Submission.Rejected -> {
                throw result.failure
            }

            is Submission.Uncertain -> {
                state = state.copy(error = R.string.work_unconfirmed, draft = null)
                cool(repo, result.retryAt)
            }
        }
    }

    private fun needsReconciliation(
        repo: WorkRepository,
        failure: GarageFailure,
        command: WorkCommand,
    ): Boolean {
        val apiFailure = failure as? ApiFailure
        // A fresh rate-limit rejection precedes the handler. An earlier uncertain keyed attempt instead arrives
        // as Submission.Uncertain and stays frozen, even when this particular attempt was throttled.
        if (apiFailure != null && apiFailure.throttled()) {
            state = state.copy(error = message(failure), stale = refreshPending)
            cool(repo, apiFailure.retryAt)
            return false
        }
        val conflict = apiFailure?.code == "Job.RevisionConflict"
        if (conflict) {
            apiFailure.currentAs<JobDetailDto>()?.takeIf { it.id == repo.jobId }?.let { host?.applyDetail?.invoke(it) }
        }
        val uncertain = apiFailure.mayHaveCommitted()
        val close = apiFailure?.code in CLOSE_DRAFT || (uncertain && command.operation != null)
        state =
            state.copy(
                draft = if (close) null else state.draft,
                error = if (uncertain) R.string.work_unconfirmed else message(failure),
                review = conflict || (uncertain && command.operation == null),
                unconfirmed = uncertain,
                blocked = apiFailure?.lineIds.orEmpty().toSet(),
                awaitingDelivery = uncertain && command.delivery,
            )
        cool(repo, apiFailure?.retryAt)
        return true
    }

    private fun ApiFailure.throttled() = status == 429 || (status == 503 && code == "RateLimit.Unavailable")

    private fun ApiFailure?.mayHaveCommitted() = this == null || status >= 500 || status in setOf(408, 425)

    private fun runTask(block: suspend (WorkRepository) -> Unit) {
        val repo = repository ?: return
        if (!current(repo) || state.busy || state.cooling) return
        state = state.copy(busy = true)
        task =
            viewModelScope.launch {
                try {
                    block(repo)
                } catch (failure: GarageFailure) {
                    if (current(repo) && !lost(failure)) {
                        readFailed = true
                        state = state.copy(error = message(failure), stale = true)
                        cool(repo, (failure as? ApiFailure)?.retryAt)
                    }
                } finally {
                    if (current(repo)) {
                        state = state.copy(busy = false)
                        if (refreshPending && !state.cooling) resume()
                    }
                }
            }
    }

    private fun lost(failure: GarageFailure): Boolean {
        if (failure !is ApiFailure) return false
        val denied = failure.code == null && failure.status in setOf(403, 404)
        if (!denied && failure.code !in setOf("Job.NotFound", "Auth.Forbidden")) return false
        val callback = host?.lost
        reset()
        callback?.invoke()
        return true
    }

    private fun message(failure: GarageFailure): Int {
        val apiFailure = failure as? ApiFailure
        return ErrorText.forFailure(apiFailure?.code, apiFailure?.status, failure is NetworkFailure)
    }

    private fun cool(
        repo: WorkRepository,
        until: Instant?,
    ) {
        if (!coolingDown(until)) return
        state = state.copy(retryAt = until)
        // An earlier timer must not end a newer, later deadline early.
        cooldown?.cancel()
        cooldown =
            viewModelScope.launch {
                waitFor(until?.plusMillis(1))
                if (!current(repo)) return@launch
                state = state.copy(retryAt = null)
                // Reconcile uncertain results and failed reads only. An expired timer never repeats a write.
                if (state.stale || refreshPending) resume()
            }
    }

    private suspend fun fetch(repo: WorkRepository) {
        refreshPending = false
        val work = repo.load()
        if (!current(repo)) return
        val pending = repo.pending()
        if (!current(repo)) return
        if (work.revision < detailRevision && refreshPending) return
        val previous = state.rules?.work?.revision
        apply(work, repo)
        refreshPending = false
        if (readFailed) state = state.copy(error = null)
        readFailed = false
        reconcile(work, pending, previous)
    }

    private fun reconcile(
        work: JobWorkDto,
        pending: List<PendingOperation>,
        previous: Int?,
    ) {
        val changed = previous != null && previous != work.revision
        val delivered = state.awaitingDelivery && work.workStatus == JobWorkStatus.Delivered
        val changedDraft = changed && state.draft != null && state.draft !is EntryDraft && state.draft !is ForgetDraft
        state =
            state.copy(
                pending = pending,
                stale = false,
                review = !delivered && (state.review || changedDraft),
                error = if (delivered) null else state.error,
                notice = if (delivered) R.string.work_delivered else state.notice,
                awaitingDelivery = false,
            )
    }

    private fun apply(
        work: JobWorkDto,
        repo: WorkRepository,
    ) {
        checkRevision(work)
        val rules = WorkRules(work, repo.workspace)
        val draft =
            when (val d = state.draft) {
                is AnswerDraft -> {
                    d.takeIf { rules.canRecord && it.documentId == rules.latest?.documentId }
                }

                is FinishDraft -> {
                    d.takeIf { if (it.delivery) it.valid(rules) else rules.canComplete }
                }

                is EntryDraft -> {
                    work.lines
                        .find { rules.canEdit && it.id == d.lineId }
                        ?.takeIf { if (d.correction) it.canCorrectUsage else it.canRecordUsage }
                        ?.let(d::refresh)
                }

                is ItemEditor -> {
                    d.takeIf { itemStillEditable(it, rules) }
                }

                is RemoveItem -> {
                    d.takeIf { rules.editableLine(d.id)?.entries?.isEmpty() == true }
                }

                else -> {
                    d
                }
            }
        // Blocking line IDs describe one revision. A newer revision or a removed line retires the warning.
        val same = state.rules?.work?.revision == work.revision
        val blocked = if (same) state.blocked.filterTo(mutableSetOf()) { id -> work.lines.any { it.id == id } } else emptySet()
        state = state.copy(rules = rules, draft = draft, blocked = blocked)
    }

    private fun checkRevision(work: JobWorkDto) {
        if (work.revision < detailRevision) throw ProtocolFailure()
        val lock = completedRevision
        if (lock != null && (work.revision < lock || (work.revision == lock && work.workStatus != JobWorkStatus.WorkComplete))) {
            throw ProtocolFailure()
        }
        if (work.workStatus == JobWorkStatus.WorkComplete) completedRevision = work.revision
    }

    private fun itemStillEditable(
        d: ItemEditor,
        rules: WorkRules,
    ): Boolean {
        if (!rules.canEdit || rules.setPrices != state.rules?.setPrices) return false
        return d.lineId == null || rules.editableLine(d.lineId) != null
    }

    private companion object {
        val CLOSE_DRAFT =
            setOf(
                "Line.HasWork",
                "Completion.LinesNeedApproval",
                "Estimate.ReasonsMissing",
                "Work.EntryIdTaken",
                "Job.RequestKeyReused",
            )
    }
}

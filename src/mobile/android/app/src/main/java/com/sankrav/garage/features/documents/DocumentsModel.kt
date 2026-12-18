package com.sankrav.garage.features.documents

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
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.Submission
import com.sankrav.garage.core.documents.DocumentKind
import com.sankrav.garage.core.documents.DocumentRepository
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentVersionDto
import com.sankrav.garage.core.documents.PdfStore
import com.sankrav.garage.core.documents.ReceiptRequest
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.work.desk
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.util.UUID

/**
 * Screen 13 for one job at a time. Views render [state] and dispatch; this model owns every request, the frozen
 * receipt key and the in-memory link URL. A workspace or job change drops everything, including late replies.
 */
internal class DocumentsModel(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val journal: OperationJournal,
    private val pdfs: PdfStore,
    private val readinessInterval: Long = READINESS_INTERVAL_MS,
) : ViewModel() {
    var state by mutableStateOf(DocumentsState())
        internal set
    internal var repository: DocumentRepository? = null
        private set
    internal var host: DocumentsHost? = null
        private set
    private var job: JobDetailDto? = null
    internal val detail get() = job
    private var task: Job? = null
    private var cooldown: Job? = null
    private var readiness: Job? = null
    private var handoffs = 0L
    private var refreshPending = false
    private var checksStopped = false
    private var waitingPhotos = false
    private var includeUploads = false
    val links = DocumentLinks(this, viewModelScope)

    fun reset() {
        task?.cancel()
        cooldown?.cancel()
        readiness?.cancel()
        refreshPending = false
        checksStopped = false
        waitingPhotos = false
        includeUploads = false
        repository = null
        host = null
        job = null
        state = DocumentsState()
    }

    fun matches(
        workspace: Workspace,
        detail: JobDetailDto,
    ) = repository?.workspace?.epoch == workspace.epoch && repository?.jobId == detail.id

    fun bind(
        workspace: Workspace,
        detail: JobDetailDto,
        callbacks: DocumentsHost,
    ) {
        val fresh = !matches(workspace, detail)
        if (fresh) {
            reset()
            repository = DocumentRepository(api, session, journal, pdfs, workspace, detail.id)
        }
        // An estimate, completion or delivery saved on Work advances the revision and may have frozen a new version.
        val advanced = !fresh && detail.revision > (job?.revision ?: Int.MAX_VALUE)
        host = callbacks
        job = detail
        if (fresh) {
            reload()
        } else if (advanced) {
            refresh()
        }
    }

    val desk get() = repository?.workspace?.role?.desk == true

    /** Receipts are an adviser task. Like the server and the web app, only completed work refuses a new receipt. */
    val canCreate get() = desk && job?.workStatus.let { it != null && it != JobWorkStatus.WorkComplete }

    internal fun current(repo: DocumentRepository) =
        repository === repo && (session.state.value as? SessionState.Active)?.workspace?.epoch == repo.workspace.epoch

    fun reload() =
        launchTask { repo ->
            state = state.copy(error = null, notice = null)
            fetch(repo)
        }

    /** Reads the versions and links. Saved photos matter only to a new receipt, so [withPhotos] is off elsewhere. */
    internal suspend fun fetch(
        repo: DocumentRepository,
        withPhotos: Boolean = canCreate,
    ) {
        refreshPending = false
        val settled = withPhotos && !waitingPhotos
        val documents = repo.load()
        if (!current(repo)) return
        val photos = if (withPhotos) repo.savedPhotos() else state.photos
        if (!current(repo)) return
        val pending = repo.pending()
        if (!current(repo)) return
        val ids = photos.map { it.id }
        val receipt = state.receipt ?: ReceiptDraft(DocumentRules.language(documents.defaultLanguage), ids)
        val selected = receipt.selected.filter { it in ids }
        // Keep language, order and deliberate deselections when the last staged upload finishes.
        val added = if (withPhotos && includeUploads) ids - state.photos.map { it.id }.toSet() else emptyList()
        if (settled && !waitingPhotos && !refreshPending) includeUploads = false
        val kept = receipt.copy(selected = (selected + added).distinct())
        val ready =
            documents.versions
                .filter { it.pdfReady }
                .map { it.id }
                .toSet()
        state =
            state.copy(
                documents = documents,
                photos = photos,
                receipt = kept,
                pending = pending,
                loadFailed = false,
                preparing = state.preparing - ready,
            )
        watchReadiness(repo)
    }

    fun uploads(count: Int) {
        val wasWaiting = waitingPhotos
        waitingPhotos = count > 0
        if (waitingPhotos && firstReceipt) includeUploads = true
        if (wasWaiting && !waitingPhotos && includeUploads) refresh()
    }

    val firstReceipt: Boolean
        get() {
            val versions = state.documents?.versions ?: return true
            return versions.none { it.kind == DocumentKind.Intake }
        }

    fun shareReceipt() {
        val receipt = state.receipt ?: return
        val revision = job?.revision ?: return
        if (!canCreate || !state.writeable || waitingPhotos || !firstReceipt) return
        val request = ReceiptRequest("Intake", revision, UUID.randomUUID().toString(), receipt.language, receipt.selected)
        submit(request, retry = false, share = true)
    }

    fun setLanguage(language: String) {
        val receipt = state.receipt ?: return
        if (language in DocumentRules.SUPPORTED_LANGUAGES && !state.busy) state = state.copy(receipt = receipt.copy(language = language))
    }

    /** Selecting appends to the end of the order; deselecting removes only that photo. */
    fun togglePhoto(id: String) {
        val receipt = state.receipt ?: return
        if (state.busy || state.photos.none { it.id == id }) return
        val next = if (id in receipt.selected) receipt.selected - id else receipt.selected + id
        state = state.copy(receipt = receipt.copy(selected = next))
    }

    fun preview() {
        val receipt = state.receipt ?: return
        val revision = job?.revision ?: return
        if (!canCreate || !state.writeable) return
        launchTask { repo ->
            val preview = repo.preview(revision, receipt.language, receipt.selected)
            if (current(repo)) state = state.copy(sheet = DocumentSheet.Preview(preview, receipt))
        }
    }

    /** The key is minted here, on an explicit tap, never during composition or a refresh. */
    fun saveReceipt() {
        val sheet = state.sheet as? DocumentSheet.Preview ?: return
        if (!canCreate || !state.writeable) return
        val draft = sheet.draft
        val request =
            ReceiptRequest("Intake", sheet.preview.jobRevision, UUID.randomUUID().toString(), draft.language, draft.selected)
        submit(request, retry = false)
    }

    fun retry(id: String) {
        val pending = state.pending.singleOrNull { it.id == id } ?: return
        val repo = repository ?: return
        if (!pending.readable || pending.state == OperationState.Rejected || !canCreate || state.busy || state.retryAt != null) return
        val request =
            try {
                repo.frozen(pending)
            } catch (_: GarageFailure) {
                return
            }
        submit(request, retry = true)
    }

    fun forget(id: String) {
        if (state.pending.none { it.id == id }) return
        launchTask { repo ->
            repo.forget(id)
            if (current(repo)) state = state.copy(pending = state.pending.filterNot { it.id == id })
        }
    }

    private fun submit(
        request: ReceiptRequest,
        retry: Boolean,
        share: Boolean = false,
        recipient: String? = job?.customerEmail?.trim(),
    ) = launchTask { repo ->
        state = state.copy(error = null, notice = null)
        when (val result = repo.saveReceipt(request, retry)) {
            is Submission.Confirmed -> {
                if (!current(repo)) return@launchTask
                saved(result.value)
                host?.refreshJob?.invoke()
                if (share) links.offer(result.value, repo, recipient)
                if (current(repo)) fetch(repo)
            }

            is Submission.Uncertain -> {
                if (!current(repo)) return@launchTask
                state = state.copy(sheet = null, error = R.string.documents_receipt_unconfirmed, pending = repo.pending())
                cool(repo, result.retryAt)
            }

            is Submission.Rejected -> {
                rejected(repo, result.failure)
            }
        }
    }

    // Link creation is independent. A rejected link must leave a confirmed receipt available to share again.
    private fun saved(version: DocumentVersionDto) {
        val documents = state.documents
        state =
            state.copy(
                documents = documents?.copy(versions = listOf(version) + documents.versions.filterNot { it.id == version.id }),
                sheet = null,
                notice = R.string.documents_version_saved,
                noticeArg = version.version.toString(),
            )
    }

    private suspend fun rejected(
        repo: DocumentRepository,
        failure: ApiFailure,
    ) {
        if (!current(repo) || lost(failure)) return
        jobChanged(repo, failure)
        state = state.copy(sheet = null, error = message(failure), pending = repo.pending())
        cool(repo, failure.retryAt)
    }

    fun dismissSheet() {
        if (state.busy) return
        // Closing the created-link sheet drops the only copy of its URL.
        state = state.copy(sheet = null)
    }

    /** Downloads the PDF, then hands the private file to the view once. A pending PDF is refreshed, never recreated. */
    fun openPdf(
        version: DocumentVersionDto,
        print: Boolean,
    ) {
        val detail = job ?: return
        if (!desk || state.busy) return
        if (!version.pdfReady) return markPreparing(version)
        launchTask { repo ->
            state = state.copy(downloading = version.id, error = null, notice = null)
            try {
                val file = repo.pdf(version, detail.jobNumber)
                if (!current(repo)) return@launchTask
                val title = DocumentRules.fileName(version.kind, detail.jobNumber, version.version)
                state = state.copy(handoff = PdfHandoff(++handoffs, file, title, print))
            } catch (failure: ApiFailure) {
                if (failure.code != "Document.PdfNotReady") throw failure
                if (current(repo)) markPreparing(version)
            } finally {
                if (current(repo)) state = state.copy(downloading = null)
            }
        }
    }

    private fun markPreparing(version: DocumentVersionDto) {
        state = state.copy(preparing = state.preparing + version.id, notice = R.string.documents_pdf_preparing, noticeArg = null)
        repository?.let { repo -> watchReadiness(repo) }
    }

    private val waiting
        get() =
            state.preparing.isNotEmpty() ||
                state.documents
                    ?.versions
                    .orEmpty()
                    .any { !it.pdfReady }

    /**
     * A rendered PDF appears on a later read. Checks a few times while the tab is on screen, then stops the spinner and
     * waits for staff. A PDF the list called ready but the download did not ([DocumentsState.preparing]) counts too.
     */
    private fun watchReadiness(repo: DocumentRepository) {
        if (!waiting || checksStopped || readiness?.isActive == true) return
        readiness =
            viewModelScope.launch {
                repeat(READINESS_CHECKS) {
                    delay(readinessInterval)
                    if (!current(repo) || !waiting) return@launch
                    if (!state.busy && !coolingDown(state.retryAt) && !checked(repo)) return@launch
                }
                if (current(repo)) state = state.copy(preparing = emptySet())
            }
    }

    private suspend fun checked(repo: DocumentRepository): Boolean =
        try {
            fetch(repo, withPhotos = false)
            true
        } catch (_: GarageFailure) {
            // StorageFailure is a GarageFailure too: a background read gives up quietly either way.
            false
        }

    /** The tab left the screen or the app went to the background: background reads stop until [returned]. */
    fun stopChecks() {
        checksStopped = true
        readiness?.cancel()
    }

    /** A job revision moved on while a request was running or cooling down: read once it has finished. */
    private fun refresh() {
        refreshPending = state.busy || coolingDown(state.retryAt)
        if (!refreshPending) launchTask { repo -> fetch(repo) }
    }

    /** Called by the view once it has launched (or failed to launch) the handoff. */
    fun handedOff(
        id: Long,
        launched: Boolean,
    ) {
        if (state.handoff?.id != id) return
        state = state.copy(handoff = null, error = if (launched) state.error else R.string.documents_no_viewer)
    }

    /** Back on the tab, or back from the viewer: its temporary read access ends here and readiness checks resume. */
    fun returned() {
        revokeGrants()
        checksStopped = false
        repository?.takeIf(::current)?.let(::watchReadiness)
    }

    fun revokeGrants() = pdfs.revokeAll()

    internal fun launchTask(block: suspend (DocumentRepository) -> Unit) {
        val repo = repository ?: return
        if (!current(repo) || state.busy || coolingDown(state.retryAt)) return
        state = state.copy(busy = true)
        // A background readiness read must not land on top of what this task reads or writes. It restarts afterwards.
        readiness?.cancel()
        task =
            viewModelScope.launch {
                try {
                    block(repo)
                } catch (_: StorageFailure) {
                    // Caught first: a StorageFailure is also a GarageFailure, but it is the phone's, not the server's.
                    if (current(repo)) state = state.copy(error = R.string.documents_storage_failed, notice = null)
                } catch (failure: GarageFailure) {
                    if (current(repo) && !lost(failure)) failed(repo, failure)
                } finally {
                    if (current(repo)) {
                        state = state.copy(busy = false)
                        if (refreshPending) refresh() else watchReadiness(repo)
                    }
                }
            }
    }

    private fun failed(
        repo: DocumentRepository,
        failure: GarageFailure,
    ) {
        (failure as? ApiFailure)?.let { jobChanged(repo, it) }
        state = state.copy(error = message(failure), loadFailed = state.documents == null)
        cool(repo, (failure as? ApiFailure)?.retryAt)
    }

    /**
     * A stale revision or a job closed elsewhere: take the server's current job when it sent one, otherwise read it, so
     * the next preview or save uses the latest revision instead of failing the same way again.
     */
    private fun jobChanged(
        repo: DocumentRepository,
        failure: ApiFailure,
    ) {
        if (failure.code !in setOf("Job.RevisionConflict", "Job.Closed")) return
        val current = failure.currentAs<JobDetailDto>()?.takeIf { it.id == repo.jobId }
        if (current != null) host?.applyDetail?.invoke(current) else host?.refreshJob?.invoke()
    }

    internal fun lost(failure: GarageFailure): Boolean {
        if (failure !is ApiFailure) return false
        val denied = failure.code == null && failure.status in setOf(403, 404)
        if (!denied && failure.code !in setOf("Job.NotFound", "Auth.Forbidden")) return false
        val callback = host?.lost
        reset()
        callback?.invoke()
        return true
    }

    internal fun message(failure: GarageFailure): Int {
        val apiFailure = failure as? ApiFailure
        return ErrorText.forFailure(apiFailure?.code, apiFailure?.status, failure is NetworkFailure)
    }

    internal fun cool(
        repo: DocumentRepository,
        until: java.time.Instant?,
    ) {
        if (!coolingDown(until)) return
        state = state.copy(retryAt = until)
        cooldown?.cancel()
        cooldown =
            viewModelScope.launch {
                waitFor(until?.plusMillis(1))
                if (!current(repo)) return@launch
                state = state.copy(retryAt = null)
                if (refreshPending) refresh()
            }
    }

    override fun onCleared() {
        reset()
    }

    internal companion object {
        private const val READINESS_CHECKS = 6
        const val READINESS_INTERVAL_MS = 10_000L
    }
}

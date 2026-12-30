package com.sankrav.garage

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil3.ImageLoader
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.documents.DocumentsHost
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.documents.DocumentsTab
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobTabSlot
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.jobs.JobsRoute
import com.sankrav.garage.features.jobs.JobsState
import com.sankrav.garage.features.notes.NotesModel
import com.sankrav.garage.features.notes.NotesTab
import com.sankrav.garage.features.photos.PhotosModel
import com.sankrav.garage.features.photos.PhotosTab
import com.sankrav.garage.features.work.WorkHost
import com.sankrav.garage.features.work.WorkModel
import com.sankrav.garage.features.work.WorkTab
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.retryWhen
import kotlinx.coroutines.launch

/** Cross-feature routing lives above the adaptive panes. No feature owns another feature's state. */
internal class JobFeatures(
    val photos: PhotosModel,
    val notes: NotesModel,
    val work: WorkModel,
    val documents: DocumentsModel,
    val outbox: Outbox,
    val images: () -> ImageLoader,
) {
    fun reset() {
        photos.reset()
        notes.reset()
        work.reset()
        documents.reset()
    }

    fun open(
        jobs: JobsModel,
        item: OutboxItem,
    ) {
        jobs.select(item.jobId)
        jobs.selectTab(if (item.itemType == OutboxType.NOTE) JobTab.Notes else JobTab.Photos)
    }
}

@Composable
internal fun observeEvidence(
    workspace: Workspace,
    features: FeatureModels,
    online: Boolean,
): List<OutboxItem>? =
    key(workspace.epoch) {
        val tabs = features.tabs
        val jobs = features.jobs
        val rows =
            remember {
                tabs.outbox
                    .observe(workspace)
                    .map<List<OutboxItem>, List<OutboxItem>?> { it }
                    .retryWhen { _, _ ->
                        emit(null)
                        delay(QUEUE_RETRY_MS)
                        true
                    }
            }
        val queue by rows.collectAsStateWithLifecycle(initialValue = null)
        val scope = rememberCoroutineScope()
        LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
            // Back from a PDF viewer or the print service, whichever screen is showing: its read access ends.
            tabs.documents.revokeGrants()
            scope.launch { tabs.wake() }
            if (jobs.state.value.epoch == workspace.epoch) jobs.refreshJob()
        }
        LaunchedEffect(online) {
            if (online) tabs.wake()
        }
        LaunchedEffect(tabs) {
            tabs.outbox.events.collect { event ->
                val state = jobs.state.value
                if (event.epoch == workspace.epoch && state.epoch == workspace.epoch) {
                    if (event.blocked) {
                        jobs.loseAccess(event.jobId, fromQueue = true)
                    } else if (state.selectedId == event.jobId) {
                        jobs.refreshJob()
                        tabs.photos.reload()
                    }
                }
            }
        }
        queue?.filter { it.belongsTo(workspace.scope) && !it.jobId.startsWith("intake:") }
    }

private suspend fun JobFeatures.wake() {
    try {
        outbox.wake()
    } catch (_: GarageFailure) {
        // The durable queue remains visible. The next foreground or connectivity signal tries again.
    }
}

internal fun List<OutboxItem>.uploadingPhotos(jobId: String?): Int =
    count {
        it.jobId == jobId && it.itemType == OutboxType.PHOTO &&
            it.state in setOf(OutboxState.PREPARING, OutboxState.WAITING, OutboxState.UPLOADING)
    }

@Composable
internal fun JobDestination(
    workspace: Workspace,
    features: FeatureModels,
    queue: List<OutboxItem>?,
    onAction: (ShellAction) -> Unit,
) {
    val jobs = features.jobs
    val tabs = features.tabs
    val book by jobs.state.collectAsStateWithLifecycle()
    val id = book.selectedId
    BindJobState(book, jobs, tabs, workspace)
    val items = queue.orEmpty()
    val photoCount = queue?.uploadingPhotos(id)
    val slots =
        listOf(
            JobTabSlot(JobTab.Photos, photoCount ?: 0) { scope ->
                PhotosTab(tabs.photos, scope.workspace, scope.job, scope.refreshJob)
            },
            JobTabSlot(JobTab.Work) { scope ->
                WorkTab(
                    tabs.work,
                    scope.workspace,
                    scope.job,
                    WorkHost(
                        { if (jobs.state.value.selectedId == scope.job.id) jobs.openJob(scope.job.id) },
                        jobs::applyCurrent,
                        { jobs.loseAccess(scope.job.id) },
                        jobs::editCustomer,
                    ),
                )
            },
            JobTabSlot(JobTab.Notes) { scope -> NotesTab(tabs.notes, scope.workspace, scope.job, items) },
            JobTabSlot(JobTab.Documents) { scope ->
                val refresh = { if (jobs.state.value.selectedId == scope.job.id) jobs.openJob(scope.job.id) }
                // A saved customer email leaves the job revision as it was, so Work reads its contact flags itself.
                val customer = {
                    refresh()
                    if (tabs.work.matches(scope.workspace, scope.job)) tabs.work.contactsChanged()
                }
                val host =
                    DocumentsHost(refresh, jobs::applyCurrent, { jobs.loseAccess(scope.job.id) }, customer) {
                        if (jobs.state.value.selectedId == scope.job.id) jobs.selectTab(JobTab.Photos)
                    }
                DocumentsTab(tabs.documents, scope.workspace, scope.job, host, tabs.images(), photoCount)
            },
        )
    JobsRoute(jobs, workspace, onNewJob = { onAction(ShellAction.NewJob) }, tabs = slots)
}

@Composable
private fun BindJobState(
    book: JobsState,
    jobs: JobsModel,
    tabs: JobFeatures,
    workspace: Workspace,
) {
    SideEffect {
        book.detail?.job?.let {
            tabs.photos.observeJob(it)
            tabs.notes.observeJob(it)
        }
    }
    LaunchedEffect(tabs.photos.pendingPickerJob, workspace.epoch, book.epoch) {
        if (book.epoch == workspace.epoch) {
            tabs.photos.restorePickerJob(workspace, jobs::select)?.let { jobs.selectTab(JobTab.Photos) }
        }
    }
    val rules = tabs.work.state.rules
    LaunchedEffect(book.detail?.job, rules, workspace.epoch) {
        val job = book.detail?.job
        if (job == null || book.epoch != workspace.epoch) return@LaunchedEffect
        val fresh = rules?.takeIf { tabs.work.matches(workspace, job) && it.work.revision >= job.revision }
        jobs.customerPermission(job.id, job.workStatus != JobWorkStatus.WorkComplete && fresh?.canEditCustomer != false)
        if (fresh?.completed == true && job.workStatus != JobWorkStatus.WorkComplete) {
            // Close the edit window even if the detail refresh following a successful completion failed.
            jobs.lockCompleted(
                job.copy(
                    workStatus = JobWorkStatus.WorkComplete,
                    revision = fresh.work.revision,
                    delayReason = JobDelayReason.None,
                    allowedStatuses = emptyList(),
                ),
            )
        }
    }
}

private const val QUEUE_RETRY_MS = 5_000L

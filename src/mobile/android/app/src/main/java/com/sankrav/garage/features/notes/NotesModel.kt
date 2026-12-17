package com.sankrav.garage.features.notes

import androidx.annotation.StringRes
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.text.input.TextFieldValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobNoteDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.ErrorText
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

internal const val NOTE_LIMIT = 4_000

/**
 * Retry follows the item's own job, not the job on screen. The last lock seen for that job decides; a job not seen
 * since the failure is treated as locked when the item itself failed with Job.Closed.
 */
internal fun retryAllowed(
    item: OutboxItem,
    observedLock: Boolean?,
): Boolean = item.canRetry && !(observedLock ?: (item.errorCode == "Job.Closed"))

/** A note with the same ID but a different author or body is a conflict. Keep both copies visible for review. */
internal fun pendingNotes(
    items: List<OutboxItem>,
    saved: List<JobNoteDto>,
    jobId: String,
    workspace: Workspace,
): List<OutboxItem> {
    val byId = saved.associateBy { it.id }
    return items.filter { item ->
        val note = byId[item.id]
        item.itemType == OutboxType.NOTE &&
            item.jobId == jobId && item.belongsTo(workspace.scope) &&
            (note == null || note.memberId != item.memberId || note.body != item.noteBody)
    }
}

/** Draft text never enters saved state. Only the explicit Add action creates an outbox row. */
internal class NotesModel(
    private val outbox: Outbox,
) : ViewModel() {
    var draft by mutableStateOf(TextFieldValue())
        private set
    var submitting by mutableStateOf(false)
        private set
    var sheet by mutableStateOf(false)
        private set
    var discardId by mutableStateOf<String?>(null)
        private set
    var error by mutableStateOf<Int?>(null)
        private set
    var queueError by mutableStateOf<Int?>(null)
        private set
    var queued by mutableStateOf<Long?>(null)
        private set
    private var lockedJob by mutableStateOf<String?>(null)
    private val noteLocks = mutableStateMapOf<String, Boolean>()
    private val photoLocks = mutableStateMapOf<String, Boolean>()
    private var pendingAdd: Job? = null
    private var generation = 0L
    private var notices = 0L

    fun reset() {
        generation++
        pendingAdd?.cancel()
        pendingAdd = null
        lockedJob = null
        noteLocks.clear()
        photoLocks.clear()
        draft = TextFieldValue()
        submitting = false
        queueError = null
        queued = null
        sheet = false
        discardId = null
        error = null
    }

    fun observeJob(job: JobDetailDto) {
        photoLocks[job.id] = job.workStatus.workLocked
        noteLocks[job.id] = job.workStatus == JobWorkStatus.WorkComplete
        val locked = job.id.takeIf { job.workStatus == JobWorkStatus.WorkComplete }
        if (lockedJob == locked) return
        lockedJob = locked
        if (locked != null) {
            pendingAdd?.cancel()
            submitting = false
            queued = null
            error = null
        }
    }

    fun canRetry(item: OutboxItem): Boolean {
        val locks = if (item.itemType == OutboxType.PHOTO) photoLocks else noteLocks
        return retryAllowed(item, locks[item.jobId])
    }

    fun edit(value: TextFieldValue) {
        if (!submitting && lockedJob == null) draft = value
    }

    fun showQueue(show: Boolean) {
        if (sheet != show) discardId = null
        sheet = show
        queueError = null
    }

    fun reconcileQueue(items: List<OutboxItem>) {
        if (discardId != null && items.none { it.id == discardId }) discardId = null
        if (sheet && items.isEmpty()) showQueue(false)
    }

    fun shown(id: Long) {
        if (queued == id) queued = null
    }

    fun add(
        workspace: Workspace,
        jobId: String,
    ) {
        val body = draft.text.trim()
        if (lockedJob == jobId || submitting || body.length !in 1..NOTE_LIMIT) return
        submitting = true
        val active = generation
        pendingAdd =
            perform(queue = false) {
                try {
                    outbox.addNote(workspace, jobId, body)
                    if (active == generation) {
                        draft = TextFieldValue()
                        queued = ++notices
                    }
                } finally {
                    if (active == generation) submitting = false
                }
            }
    }

    fun retry(
        workspace: Workspace,
        item: OutboxItem,
    ) {
        if (canRetry(item)) perform { outbox.retry(workspace, item.id) }
    }

    fun confirmDiscard(id: String?) {
        discardId = id
    }

    fun discard(workspace: Workspace) {
        val id = discardId ?: return
        discardId = null
        perform { outbox.discard(workspace, id) }
    }

    fun block(
        workspace: Workspace,
        jobId: String,
    ) {
        perform { outbox.block(workspace, jobId) }
    }

    private fun perform(
        queue: Boolean = sheet,
        action: suspend () -> Unit,
    ): Job {
        val active = generation
        if (queue) queueError = null else error = null
        return viewModelScope.launch {
            try {
                action()
            } catch (failure: GarageFailure) {
                if (active == generation) {
                    if (queue) queueError = message(failure) else error = message(failure)
                }
            }
        }
    }

    @StringRes
    private fun message(failure: GarageFailure): Int =
        when (failure) {
            is StorageFailure -> R.string.outbox_save_error
            is ApiFailure -> ErrorText.forFailure(failure.code, failure.status)
            is NetworkFailure -> R.string.error_network_unreachable
            else -> R.string.error_generic
        }
}

internal fun OutboxItem.stateLabel(): Int =
    when (state) {
        OutboxState.PREPARING -> R.string.photos_state_preparing
        OutboxState.WAITING -> R.string.photos_state_waiting
        OutboxState.UPLOADING -> R.string.photos_state_uploading
        OutboxState.FAILED -> R.string.photos_state_failed
        OutboxState.BLOCKED -> R.string.photos_state_blocked
    }

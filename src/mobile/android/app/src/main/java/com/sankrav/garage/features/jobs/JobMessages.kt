package com.sankrav.garage.features.jobs

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobMessageKind
import com.sankrav.garage.core.api.JobMessageStatus
import com.sankrav.garage.core.api.JobMessagesDto
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.SendJobMessageRequest
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.Instant
import java.util.UUID

internal data class MessagesState(
    val jobId: String? = null,
    val view: JobMessagesDto? = null,
    val sending: Boolean = false,
    val problem: Problem? = null,
)

/** WhatsApp messages of the open job. The server sends them by itself; a press sends one that failed or could not go. */
internal class JobMessages(
    private val jobs: JobRepository,
    private val parent: CoroutineScope,
    private val saved: () -> Unit,
) {
    private val mutable = MutableStateFlow(MessagesState())
    val state: StateFlow<MessagesState> = mutable.asStateFlow()
    private var work: Job? = null
    private var retryAt: Instant? = null

    /** Kept after a lost reply, so pressing again repeats the same request. */
    private var pending: SendJobMessageRequest? = null
    private val corrections = MutableStateFlow(0)

    /** Counts reads and saved messages. A read that is not the newest of them shows an older screen and is dropped. */
    private var generation = 0

    fun clear() {
        work?.cancel()
        retryAt = null
        pending = null
        mutable.value = MessagesState()
    }

    /**
     * The customer's number or answer about messages was saved. The job keeps the details of the day it came in, so it
     * looks unchanged. An earlier refusal may no longer be true, so it goes away.
     */
    fun customerChanged() {
        mutable.update { it.copy(problem = null) }
        corrections.update { it + 1 }
    }

    /** Loads the job's messages and follows the ones on their way. */
    suspend fun follow(
        workspace: Workspace,
        jobId: String,
    ) {
        if (state.value.jobId != jobId) {
            clear()
            mutable.value = MessagesState(jobId)
        }
        corrections.collectLatest {
            readUntilAnswered(workspace, jobId)
            followStatus(workspace, jobId)
        }
    }

    /** A read without an answer is repeated: a message that staff can still stop may be missing on the screen. */
    private suspend fun readUntilAnswered(
        workspace: Workspace,
        jobId: String,
    ) {
        var pause = STATUS_CHECK_MS
        repeat(STATUS_CHECKS) {
            if (refresh(workspace, jobId)) return
            delay(pause)
            pause = minOf(pause * 2, HELD_CHECK_MS)
        }
    }

    /** Two minutes of quick checks after each change, and slow ones for as long as a message is held back. */
    private suspend fun followStatus(
        workspace: Workspace,
        jobId: String,
    ) = state.map { it.view }.distinctUntilChanged().collectLatest { view ->
        val moving = view?.messages.orEmpty().filter { it.status in onItsWay }
        var quick = 0
        while (true) {
            val leaving = Instant.now().plusMillis(STATUS_CHECK_MS)
            val held = moving.count { it.stoppableUntil?.isAfter(leaving) == true }
            quick = if (moving.size > held && quick < STATUS_CHECKS) quick + 1 else 0
            if (quick == 0 && held == 0) break
            delay(if (quick > 0) STATUS_CHECK_MS else HELD_CHECK_MS)
            refresh(workspace, jobId)
        }
    }

    /** [jobId] and [recipient] are what the pressed button showed. If either changed since, the press does nothing. */
    fun send(
        workspace: Workspace,
        jobId: String,
        kind: JobMessageKind,
        recipient: String,
    ) {
        val view = state.value.view ?: return
        if (state.value.jobId != jobId || view.recipientKey != recipient) return
        if (state.value.sending || coolingDown(retryAt)) return
        // Another number is another request, and so is a press after the first one showed up in the list (as failed).
        val lost = pending?.takeIf { it.kind == kind && it.recipientKey == recipient && !view.holds(it) }
        val request = lost ?: SendJobMessageRequest(UUID.randomUUID().toString(), kind, recipient)
        pending = request
        mutable.update { it.copy(sending = true, problem = null) }
        work =
            parent.launch {
                val outcome = attempt { jobs.sendMessage(workspace, jobId, request) }
                if (state.value.jobId != jobId) return@launch
                when (outcome) {
                    is Outcome.Done -> {
                        pending = null
                        generation++
                        mutable.update { it.copy(view = outcome.value, sending = false) }
                        saved()
                    }

                    is Outcome.Failed -> {
                        retryAt = retryAtOf(outcome.failure)
                        mutable.update { it.copy(sending = false, problem = problemOf(outcome.failure)) }
                        if (refused(outcome.failure)) {
                            pending = null
                            refresh(workspace, jobId)
                        }
                    }
                }
            }
    }

    /** The message may have left in the meantime. Then the server says no and the screen is read again. */
    fun stop(
        workspace: Workspace,
        jobId: String,
        messageId: String,
    ) {
        if (state.value.jobId != jobId || state.value.sending || coolingDown(retryAt)) return
        mutable.update { it.copy(sending = true, problem = null) }
        work =
            parent.launch {
                val outcome = attempt { jobs.stopMessage(workspace, jobId, messageId) }
                if (state.value.jobId != jobId) return@launch
                when (outcome) {
                    is Outcome.Done -> {
                        generation++
                        mutable.update { it.copy(view = outcome.value, sending = false) }
                    }

                    is Outcome.Failed -> {
                        retryAt = retryAtOf(outcome.failure)
                        mutable.update { it.copy(sending = false, problem = problemOf(outcome.failure)) }
                        if (refused(outcome.failure)) refresh(workspace, jobId)
                    }
                }
            }
    }

    /**
     * A failed read keeps what is on screen: the job itself reports that the server cannot be reached.
     * False when there was no answer.
     */
    private suspend fun refresh(
        workspace: Workspace,
        jobId: String,
    ): Boolean {
        waitFor(retryAt)
        val mine = ++generation
        val outcome = attempt { jobs.messages(workspace, jobId) }
        if (state.value.jobId != jobId || generation != mine) return true
        when (outcome) {
            is Outcome.Done -> mutable.update { it.copy(view = outcome.value) }
            is Outcome.Failed -> retryAt = retryAtOf(outcome.failure)
        }
        return outcome is Outcome.Done
    }

    /** The server answered no, so nothing was saved under this ID and the screen is out of date. */
    private fun refused(failure: GarageFailure): Boolean = failure is ApiFailure && failure.status == HTTP_CONFLICT

    private companion object {
        const val STATUS_CHECK_MS = 5_000L
        const val STATUS_CHECKS = 24

        /** A held back message only changes when it leaves or someone stops it. */
        const val HELD_CHECK_MS = 30_000L
        const val HTTP_CONFLICT = 409
    }
}

/** Sent is not the end: the delivery receipt follows. An unconfirmed message may still turn out to have arrived. */
private val onItsWay =
    setOf(JobMessageStatus.Waiting, JobMessageStatus.Queued, JobMessageStatus.Sent, JobMessageStatus.Unconfirmed)

private fun JobMessagesDto.holds(request: SendJobMessageRequest): Boolean = messages.any { it.id == request.messageId }

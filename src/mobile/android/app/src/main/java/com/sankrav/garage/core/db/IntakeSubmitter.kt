package com.sankrav.garage.core.db

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.OpenJobRequest
import com.sankrav.garage.core.api.Sent
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.Workspace
import kotlinx.serialization.SerializationException
import java.time.Instant

internal sealed interface IntakeOutcome {
    /** Opened (201) or replayed (200). The draft and record are already retired; the staged photos now belong to the confirmed job. */
    data class Opened(
        val job: JobDetailDto,
        val replayed: Boolean,
    ) : IntakeOutcome

    /**
     * "We couldn't confirm whether the job opened." Edits stay frozen until [IntakeSubmitter.submit] is retried with the
     * same request, not before [retryAt] when the server asked for a cooldown.
     */
    data class Uncertain(
        val retryAt: Instant? = null,
    ) : IntakeOutcome

    /** [keyReused] means Job.RequestKeyReused: inspect the original and the Job Book before any new job. */
    data class Rejected(
        val failure: ApiFailure,
        val keyReused: Boolean,
    ) : IntakeOutcome

    /** The draft has no customer or vehicle yet. */
    data object Incomplete : IntakeOutcome

    /** Another Open job for this membership is unresolved. It must be reconciled before any new request key is used. */
    data class Blocked(
        val requestKey: String,
    ) : IntakeOutcome
}

/** An unresolved Open job of the verified membership. [request] is null when its frozen body cannot be read. */
internal data class PendingIntake(
    val requestKey: String,
    val state: OperationState,
    val request: OpenJobRequest?,
    /** Vehicle and customer as they were when the request was frozen; null for records written before summaries. */
    val summary: OperationSummary? = null,
)

/** Opens a job from the scope's draft exactly once, across lost replies, sign-out, recreation and process death. */
internal class IntakeSubmitter(
    private val jobs: JobRepository,
    private val journal: OperationJournal,
    private val attachPhotos: suspend (IntakeDraft, String) -> Int = { _, _ -> 0 },
    private val wakeOutbox: suspend () -> Unit = {},
) {
    /**
     * Sends the draft, or the identical frozen body when an earlier attempt is unresolved. Refuses ([IntakeOutcome.Blocked])
     * while a different Open job of the same membership is unresolved, whatever the screen shows.
     */
    suspend fun submit(
        workspace: Workspace,
        draft: IntakeDraft,
    ): IntakeOutcome {
        val scope = workspace.scope
        require(draft.scope == scope) { "Draft belongs to another membership" }
        val pending = unresolved(workspace)
        if (pending.isNotEmpty() &&
            pending.none { it.requestKey == draft.requestKey }
        ) {
            return IntakeOutcome.Blocked(pending.first().requestKey)
        }
        val body =
            journal.find(scope, draft.requestKey)?.body
                ?: draft.toOpenJobRequest()?.let(JobRepository::freeze)
                ?: return IntakeOutcome.Incomplete
        val frozen = garageJson.decodeFromString(OpenJobRequest.serializer(), body)
        var attached = 0
        val submission =
            journal.submit(
                scope,
                NewOperation(draft.requestKey, CommandType.OpenJob, null, body, draft.summary()),
                send = { jobs.open(workspace, it) },
                accept = { sent -> matches(frozen, sent) },
                onCommit = { sent -> attached = attachPhotos(draft, sent.value.id) },
            )
        // WorkManager must only see the new targets after the journal transaction commits.
        if (submission is Submission.Confirmed && attached > 0) wakeOutbox()
        return when (submission) {
            is Submission.Confirmed -> IntakeOutcome.Opened(submission.value.value, submission.value.replayed)
            is Submission.Uncertain -> IntakeOutcome.Uncertain(submission.retryAt)
            is Submission.Rejected -> IntakeOutcome.Rejected(submission.failure, submission.keyCollision)
        }
    }

    /** Every unresolved Open job of [workspace]'s membership, oldest first, independent of any draft. */
    suspend fun unresolved(workspace: Workspace): List<PendingIntake> =
        journal.entries(workspace.scope).filter { it.type == CommandType.OpenJob }.map { entry ->
            PendingIntake(entry.id, entry.state, entry.body?.let(::decode), entry.summary)
        }

    /** Makes a draft rebuilt from [workspace]'s unresolved Open job durable again; see [OperationJournal.restoreDraft]. */
    suspend fun restoreDraft(
        workspace: Workspace,
        draft: IntakeDraft,
    ): Boolean {
        require(draft.scope == workspace.scope) { "Draft belongs to another membership" }
        return journal.restoreDraft(workspace.scope, draft.toEntity())
    }

    /**
     * After a Job.RequestKeyReused rejection, or an unreadable record, was checked against the Job Book, drops its
     * record so Start over can mint a new key. Returns false, keeping the record, while it could still be replayed.
     */
    suspend fun dismissReusedKey(
        workspace: Workspace,
        draft: IntakeDraft,
    ): Boolean {
        val entry = journal.entries(workspace.scope).firstOrNull { it.id == draft.requestKey } ?: return true
        val reviewable = entry.state == OperationState.Rejected || entry.body?.let(::decode) == null
        if (!reviewable) return false
        journal.discard(workspace.scope, draft.requestKey)
        return true
    }

    private fun decode(body: String): OpenJobRequest? =
        try {
            garageJson.decodeFromString(OpenJobRequest.serializer(), body)
        } catch (_: SerializationException) {
            null
        } catch (_: IllegalArgumentException) {
            null
        }

    private fun matches(
        request: OpenJobRequest,
        sent: Sent<JobDetailDto>,
    ) = sent.value.id.isNotBlank() && sent.value.customerId == request.customerId && sent.value.vehicleId == request.vehicleId
}

private fun IntakeDraft.summary() = OperationSummary(registrationNumber, makeModel, customerName, customerPhone)

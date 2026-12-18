package com.sankrav.garage.core.db

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.storage.PayloadCipher
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import java.time.Clock
import java.time.Instant

/** Keyed online commands (SPEC 7.2). [retiresDraft] commands remove their intake draft in the same transaction. */
internal enum class CommandType(
    val retiresDraft: Boolean,
) {
    OpenJob(retiresDraft = true),
    Estimate(retiresDraft = false),
    Completion(retiresDraft = false),
    WorkEntry(retiresDraft = false),
    IntakeReceipt(retiresDraft = false),
}

internal enum class OperationState {
    /** Recorded and possibly sent. A crash leaves this state; startup turns it into [Uncertain]. */
    Sending,

    /** The server may have committed it. Reconcile or retry with the identical key and body. */
    Uncertain,

    /** The key collided with a different committed request. Review before discarding. */
    Rejected,
}

internal data class PendingOperation(
    val scope: MemberScope,
    val id: String,
    val type: CommandType,
    val targetId: String?,
    val body: String,
    val submittedAt: Instant,
    val state: OperationState,
    /** Display-only; sealed with the body and never sent. Null for records written before summaries. */
    val summary: OperationSummary? = null,
    /** An unreadable record can be explicitly forgotten, never retried or treated as a blank submission. */
    val readable: Boolean = true,
) {
    override fun toString() = "PendingOperation($type, $state)"
}

internal sealed interface Submission<out T> {
    data class Confirmed<T>(
        val value: T,
    ) : Submission<T>

    /**
     * No confirmed outcome. The record stays frozen for an explicit retry with the same key and body, not before
     * [retryAt] when the server asked for a cooldown.
     */
    data class Uncertain(
        val retryAt: Instant? = null,
    ) : Submission<Nothing>

    /** A definitive rejection. [keyCollision] records stay for review; others were removed so input can change. */
    data class Rejected(
        val failure: ApiFailure,
        val keyCollision: Boolean,
    ) : Submission<Nothing>
}

/**
 * Private recovery records for keyed online commands. The exact body is sealed at rest, bound to its scope and
 * key. Records are written before the first send and removed only after a validated success or a definitive
 * rejection. Nothing here is scheduled in the background.
 */
internal class OperationJournal(
    private val operations: PendingOperationDao,
    private val drafts: IntakeDraftDao,
    private val cipher: PayloadCipher,
    private val transactor: Transactor,
    private val clock: Clock = Clock.systemUTC(),
) {
    /**
     * Every record of [scope], oldest first, without failing on one that can no longer be read: its [JournalEntry.body]
     * is null and it can only be reviewed and discarded.
     */
    suspend fun entries(scope: MemberScope): List<JournalEntry> =
        stored {
            operations.list(scope.ownerKey, scope.memberId).map { row ->
                val payload =
                    try {
                        JournalPayload.decode(cipher.open(row.payload, row.associated(scope)).decodeToString())
                    } catch (_: StorageFailure) {
                        null
                    }
                val type = CommandType.entries.firstOrNull { it.name == row.commandType }
                val state = OperationState.entries.firstOrNull { it.name == row.state } ?: OperationState.Uncertain
                JournalEntry(row.operationId, type, state, payload?.first, Instant.ofEpochMilli(row.submittedAtEpochMs), payload?.second)
            }
        }

    /** Startup: anything still sending was interrupted and has an unknown outcome. */
    suspend fun recoverInterrupted(): Int = stored { operations.moveAll(OperationState.Sending.name, OperationState.Uncertain.name) }

    suspend fun unresolved(scope: MemberScope): List<PendingOperation> =
        stored { operations.list(scope.ownerKey, scope.memberId).map { it.toOperation(scope) } }

    /** Unresolved intake receipts for one job; a damaged record is listed for review only. */
    suspend fun pendingReceipts(
        scope: MemberScope,
        jobId: String,
    ): List<PendingOperation> =
        stored {
            operations
                .list(scope.ownerKey, scope.memberId)
                .filter { it.commandType == CommandType.IntakeReceipt.name && it.targetId == jobId }
                .map { it.forReview(scope) }
        }

    /** An unrelated damaged record must never block a different job's work screen. */
    suspend fun pendingWork(
        scope: MemberScope,
        jobId: String,
    ): List<PendingOperation> =
        stored {
            operations
                .list(scope.ownerKey, scope.memberId)
                .filter { it.commandType in WORK_TYPES && it.targetId?.substringBefore('/') == jobId }
                .map { it.forReview(scope) }
        }

    suspend fun find(
        scope: MemberScope,
        id: String,
    ): PendingOperation? = stored { operations.find(scope.ownerKey, scope.memberId, id)?.toOperation(scope) }

    /**
     * Records [body] under [id] before sending it, or resends the identical frozen body when [id] is already
     * recorded. [accept] validates the decoded success against the request; a mismatch stays uncertain.
     */
    suspend fun <T> submit(
        scope: MemberScope,
        operation: NewOperation,
        send: suspend (body: String) -> T,
        accept: (T) -> Boolean,
        onCommit: suspend (T) -> Unit = {},
    ): Submission<T> {
        val existing = find(scope, operation.id)
        if (existing != null) {
            check(existing.type == operation.type && existing.body == operation.body) { "Operation key reused" }
            return attempt(existing, send, accept, fresh = false, onCommit)
        }
        val recorded =
            PendingOperation(
                scope,
                operation.id,
                operation.type,
                operation.targetId,
                operation.body,
                clock.instant(),
                OperationState.Sending,
                operation.summary,
            )
        stored { operations.insert(recorded.toEntity()) }
        return attempt(recorded, send, accept, fresh = true, onCommit)
    }

    /** Retries a recorded operation with its frozen body. */
    suspend fun <T> retry(
        scope: MemberScope,
        id: String,
        send: suspend (body: String) -> T,
        accept: (T) -> Boolean,
    ): Submission<T>? = find(scope, id)?.let { attempt(it, send, accept, fresh = false) }

    /**
     * Writes back the draft of an unresolved Open job after sign-out deleted it but kept the record, so later edits are
     * saved again. In one transaction it writes only when [draft]'s key is still recorded as an Open job of its scope
     * and the scope has no draft at all: a retired or discarded request, or another draft, is never brought back or
     * overwritten, and no second key can appear.
     */
    suspend fun restoreDraft(
        scope: MemberScope,
        draft: IntakeDraftEntity,
    ): Boolean =
        stored {
            transactor.transaction {
                val record = operations.find(scope.ownerKey, scope.memberId, draft.requestKey)
                val free = drafts.find(scope.ownerKey, scope.memberId) == null
                if (record?.commandType == CommandType.OpenJob.name && free) {
                    drafts.upsert(draft)
                    true
                } else {
                    false
                }
            }
        }

    /** Removes a reviewed record without touching server data. */
    suspend fun discard(
        scope: MemberScope,
        id: String,
    ) {
        stored { operations.delete(scope.ownerKey, scope.memberId, id) }
    }

    /**
     * Sends the frozen body once. Anything but a validated success or a definitive rejection, including local
     * storage errors and unexpected exceptions, leaves the record Uncertain before the outcome is returned or rethrown.
     */
    private suspend fun <T> attempt(
        operation: PendingOperation,
        send: suspend (String) -> T,
        accept: (T) -> Boolean,
        fresh: Boolean,
        onCommit: suspend (T) -> Unit = {},
    ): Submission<T> {
        // Throws StorageFailure before anything is sent; the record, if any, is recovered at the next start.
        mark(operation, OperationState.Sending)
        return try {
            val value =
                try {
                    send(operation.body)
                } catch (failure: ApiFailure) {
                    return rejected(operation, failure, fresh)
                }
            if (accept(value)) {
                retire(operation) { onCommit(value) }
                Submission.Confirmed(value)
            } else {
                markQuietly(operation)
                Submission.Uncertain()
            }
        } catch (_: GarageFailure) {
            markQuietly(operation)
            Submission.Uncertain()
        } catch (unexpected: Throwable) {
            withContext(NonCancellable) { markQuietly(operation) }
            throw unexpected
        }
    }

    /**
     * Decides what a definitive HTTP answer proves about the original operation (C# JobsController.OpenJob ->
     * OpenJobCommandHandler -> JobPersistence.OpenJobAsync):
     * - 409 Job.RequestKeyReused: the ledger holds this key for a different body. Kept for review.
     * - Customer.NotFound, Vehicle.NotFound, Job.AssigneeNotFound, Job.VehicleNotOwnedByCustomer: raised only after
     *   RequestKeyLedger.ClaimAsync returned Claimed (no earlier attempt committed this key) and the transaction is then
     *   disposed without commit. Authoritative: removed even after an uncertain attempt.
     * - Anything else says only that this attempt did not commit: authorization, rate limiting and model validation run
     *   before the handler, and 408, 425 and 5xx may follow a commit. On a [fresh] first attempt, where nothing earlier
     *   can have reached the server, 4xx (except 408 and 425) and 503 RateLimit.Unavailable (the rate-limit filter,
     *   before the handler) prove nothing was committed, so the record is removed. Every other case stays Uncertain.
     */
    private suspend fun rejected(
        operation: PendingOperation,
        failure: ApiFailure,
        fresh: Boolean,
    ): Submission<Nothing> {
        val collision = failure.status == CONFLICT && failure.code in KEY_COLLISIONS
        val neverClaimed =
            when (operation.type) {
                CommandType.OpenJob -> failure.code in NEVER_CLAIMED

                // The ledger is checked before locking the editable job, or before validating a new usage entry.
                CommandType.Estimate -> failure.code in ESTIMATE_REJECTIONS

                CommandType.Completion -> failure.code in COMPLETION_REJECTIONS

                CommandType.WorkEntry -> failure.code in ENTRY_REJECTIONS

                // DocumentVersionHandlers checks the key before the revision and the work lock.
                CommandType.IntakeReceipt -> failure.code in RECEIPT_REJECTIONS
            }
        val unserved =
            (failure.status in CLIENT_ERRORS && failure.status !in MAY_COMMIT) ||
                (failure.status == UNAVAILABLE && failure.code == RATE_LIMIT_UNAVAILABLE)
        return when {
            collision -> {
                mark(operation, OperationState.Rejected)
                Submission.Rejected(failure, keyCollision = true)
            }

            neverClaimed || (fresh && unserved) -> {
                stored { operations.delete(operation.scope.ownerKey, operation.scope.memberId, operation.id) }
                Submission.Rejected(failure, keyCollision = false)
            }

            else -> {
                markQuietly(operation)
                Submission.Uncertain(failure.retryAt)
            }
        }
    }

    /** Removes the record, and its draft when the command retires one, in one transaction. */
    private suspend fun retire(
        operation: PendingOperation,
        onCommit: suspend () -> Unit,
    ) {
        val scope = operation.scope
        stored {
            transactor.transaction {
                operations.delete(scope.ownerKey, scope.memberId, operation.id)
                onCommit()
                if (operation.type.retiresDraft) drafts.delete(scope.ownerKey, scope.memberId, operation.id)
            }
        }
    }

    private suspend fun mark(
        operation: PendingOperation,
        state: OperationState,
    ) {
        stored { operations.updateState(operation.scope.ownerKey, operation.scope.memberId, operation.id, state.name) }
    }

    /** Marks the outcome unknown without hiding the failure being handled; startup recovery covers a failed write. */
    private suspend fun markQuietly(operation: PendingOperation) {
        try {
            mark(operation, OperationState.Uncertain)
        } catch (_: StorageFailure) {
            // The record stays Sending, which startup recovery turns into Uncertain.
        }
    }

    private fun PendingOperation.toEntity() =
        PendingOperationEntity(
            scope.ownerKey,
            scope.memberId,
            id,
            type.name,
            targetId,
            cipher.seal(JournalPayload.encode(body, summary).encodeToByteArray(), associated(scope, id, type.name, targetId)),
            submittedAt.toEpochMilli(),
            state.name,
        )

    private fun PendingOperationEntity.forReview(scope: MemberScope): PendingOperation =
        try {
            toOperation(scope)
        } catch (_: StorageFailure) {
            PendingOperation(
                scope,
                operationId,
                CommandType.valueOf(commandType),
                targetId,
                body = "",
                submittedAt = Instant.ofEpochMilli(submittedAtEpochMs),
                state = OperationState.Rejected,
                readable = false,
            )
        }

    private fun PendingOperationEntity.toOperation(scope: MemberScope): PendingOperation {
        val (body, summary) = JournalPayload.decode(cipher.open(payload, associated(scope)).decodeToString())
        return PendingOperation(
            scope,
            operationId,
            CommandType.valueOf(commandType),
            targetId,
            body,
            Instant.ofEpochMilli(submittedAtEpochMs),
            OperationState.entries.firstOrNull { it.name == state } ?: OperationState.Uncertain,
            summary,
        )
    }

    private fun PendingOperationEntity.associated(scope: MemberScope) = associated(scope, operationId, commandType, targetId)

    /** Preserve Stage 1 ciphertext. New work records also authenticate the endpoint and job/line target. */
    private fun associated(
        scope: MemberScope,
        id: String,
        type: String,
        target: String?,
    ): ByteArray {
        val original = "${scope.ownerKey}|${scope.memberId}|$id"
        return (if (type in BOUND_TYPES) "$original|$type|$target" else original).encodeToByteArray()
    }

    private companion object {
        const val CONFLICT = 409
        const val UNAVAILABLE = 503
        const val RATE_LIMIT_UNAVAILABLE = "RateLimit.Unavailable"
        val CLIENT_ERRORS = 400..499
        val MAY_COMMIT = setOf(408, 425)
        val KEY_COLLISIONS =
            setOf("Job.RequestKeyReused", "Job.NoteIdTaken", "Photo.IdTaken", "Work.EntryIdTaken", "Document.RequestKeyReused")
        val WORK_TYPES = setOf(CommandType.Estimate.name, CommandType.Completion.name, CommandType.WorkEntry.name)

        /** Records that also authenticate their endpoint and target. Stage 1 job records keep their original binding. */
        val BOUND_TYPES = WORK_TYPES + CommandType.IntakeReceipt.name

        // A matching key returns the saved version before the revision or lock is checked; these prove nothing was saved.
        // Document.PhotoNotFound is checked earlier and can follow a commit when a chosen photo was removed later.
        val RECEIPT_REJECTIONS = setOf("Job.RevisionConflict", "Job.Closed", "Document.InvalidKind", "Document.InvalidLanguage")

        // WorkDocumentStore claims before locking the job and building a version. These outcomes roll back that claim.
        val ESTIMATE_REJECTIONS =
            setOf("Job.RevisionConflict", "Job.NotFound", "Job.Closed", "Estimate.NoPricedLines", "Estimate.ReasonsMissing")
        val COMPLETION_REJECTIONS =
            setOf(
                "Job.RevisionConflict",
                "Job.NotFound",
                "Job.Closed",
                "Completion.LinesNeedApproval",
                "Completion.NothingCharged",
                "Completion.DifferenceReasonRequired",
                "Completion.InvalidBillNumber",
            )

        // WorkLineStore checks for a saved ID before WorkEntry.Create. The earlier quantity parser also emits
        // Work.InvalidEntry, but it cannot accept a previous attempt at the identical frozen decimal and reject this one.
        val ENTRY_REJECTIONS =
            setOf("Work.NegativeTotal", "Work.DeclinedNeedsConfirmation", "Line.NotFound", "Job.Closed", "Work.InvalidEntry")
        val NEVER_CLAIMED =
            setOf("Customer.NotFound", "Vehicle.NotFound", "Job.AssigneeNotFound", "Job.VehicleNotOwnedByCustomer", "Job.InvalidIntake")
    }
}

/** A record as listed for review. [type] is null for a command this build does not know; [body] null when unreadable. */
internal data class JournalEntry(
    val id: String,
    val type: CommandType?,
    val state: OperationState,
    val body: String?,
    val submittedAt: Instant,
    val summary: OperationSummary? = null,
) {
    override fun toString() = "JournalEntry($type, $state)"
}

internal class NewOperation(
    val id: String,
    val type: CommandType,
    val targetId: String?,
    val body: String,
    /** What staff need to recognise the command later; sealed with [body], never sent. */
    val summary: OperationSummary? = null,
)

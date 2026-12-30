package com.sankrav.garage.core.outbox

import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.Transactor
import com.sankrav.garage.core.db.stored
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.util.UUID

/** All read/modify/write operations hold a single Room transaction, never across file or network I/O. */
internal class OutboxStore(
    val dao: OutboxDao,
    private val db: Transactor,
    private val active: () -> Workspace?,
) {
    fun check(workspace: Workspace) {
        if (active() != workspace) throw StaleScope()
    }

    suspend fun counts(userId: String): PendingWork =
        stored {
            val byState = dao.counts(MemberScope.accountPrefix(userId)).associate { it.state to it.total }
            PendingWork(
                preparing = byState[OutboxState.PREPARING] ?: 0,
                queued = byState[OutboxState.WAITING] ?: 0,
                uploading = byState[OutboxState.UPLOADING] ?: 0,
                failed = byState[OutboxState.FAILED] ?: 0,
                blocked = byState[OutboxState.BLOCKED] ?: 0,
            )
        }

    suspend fun insert(
        workspace: Workspace,
        item: OutboxItem,
    ) = transaction(workspace) {
        if (!item.belongsTo(workspace.scope)) throw StaleScope()
        dao.insert(item)
    }

    suspend fun owned(
        workspace: Workspace,
        id: String,
    ): OutboxItem? =
        stored {
            check(workspace)
            dao.find(id)?.takeIf { it.belongsTo(workspace.scope) }
        }

    suspend fun claim(
        workspace: Workspace,
        now: Long,
        limit: Int,
    ): List<OutboxItem> =
        transaction(workspace) {
            val owner = workspace.scope
            dao.reclaim(now)
            dao.due(owner.ownerKey, owner.memberId, now, limit).map { row ->
                val claim =
                    row.copy(
                        state = OutboxState.UPLOADING,
                        claimId = UUID.randomUUID().toString(),
                        leaseUntilEpochMs = now + LEASE_MS,
                        // The wait is over for good. A released claim must never look like a photo nobody has sent yet.
                        nextRetryAtEpochMs = null,
                    )
                dao.update(claim)
                claim
            }
        }

    /** Cover cancellation between Room committing a batch and the first child coroutine starting.
     * Release only those exact claims, even after the epoch changes. Finished and superseded rows are untouched.
     */
    suspend fun <T> withClaims(
        workspace: Workspace,
        limit: Int,
        block: suspend (List<OutboxItem>) -> T,
    ): T {
        var claims = emptyList<String>()
        var stopped: CancellationException? = null
        try {
            val items =
                withContext(NonCancellable) {
                    claim(workspace, System.currentTimeMillis(), limit).also { batch ->
                        claims = batch.mapNotNull { it.claimId }
                    }
                }
            currentCoroutineContext().ensureActive()
            return block(items)
        } catch (cancelled: CancellationException) {
            stopped = cancelled
            throw cancelled
        } finally {
            if (claims.isNotEmpty()) release(workspace, claims, stopped)
        }
    }

    private suspend fun release(
        workspace: Workspace,
        claims: List<String>,
        stopped: CancellationException?,
    ) {
        try {
            withContext(NonCancellable) {
                stored { dao.release(workspace.scope.ownerKey, workspace.memberId, claims) }
            }
        } catch (failure: StorageFailure) {
            // The lease remains the fallback if Room is unavailable. Never turn a stopped worker into a retry.
            val cancellation = stopped ?: throw failure
            cancellation.addSuppressed(failure)
        }
    }

    /** A late worker, compression callback or manual retry cannot mutate a newer version of the row. */
    suspend fun replace(
        workspace: Workspace,
        expected: OutboxItem,
        next: OutboxItem?,
    ): Boolean =
        transaction(workspace) {
            if (!expected.belongsTo(workspace.scope) || dao.find(expected.id) != expected) return@transaction false
            if (next == null) {
                dao.delete(expected)
            } else {
                require(next.id == expected.id && next.jobId == expected.jobId && next.belongsTo(workspace.scope))
                dao.update(next)
            }
            true
        }

    suspend fun block(
        workspace: Workspace,
        jobId: String,
        claim: OutboxItem? = null,
    ): Boolean =
        transaction(workspace) {
            if (claim != null && dao.find(claim.id) != claim) return@transaction false
            dao.block(workspace.scope.ownerKey, workspace.memberId, jobId)
            true
        }

    private suspend fun <T> transaction(
        workspace: Workspace,
        block: suspend () -> T,
    ) = stored {
        db.transaction {
            check(workspace)
            block().also { check(workspace) }
        }
    }

    private companion object {
        // A detail read, rotation and a 120s photo send all fit. Cancellation requires no destructive state reset.
        const val LEASE_MS = 240_000L
    }
}

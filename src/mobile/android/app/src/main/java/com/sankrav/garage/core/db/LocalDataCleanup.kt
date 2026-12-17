package com.sankrav.garage.core.db

import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionParticipant

/**
 * Sign-out cleanup for Room. Drops editable drafts across every workshop of the account and keeps unresolved
 * operation records, which only the same member may reconcile after returning.
 */
internal class LocalDataCleanup(
    private val drafts: IntakeDraftDao,
    private val operations: PendingOperationDao,
) : SessionParticipant {
    override suspend fun pendingWork(userId: String): PendingWork =
        stored {
            val prefix = prefix(userId)
            // A frozen intake has a draft row too. Only warn about drafts that have no retained journal entry.
            val editable =
                drafts.listAccount(prefix).count {
                    it.edited && operations.find(it.ownerKey, it.memberId, it.requestKey) == null
                }
            PendingWork(
                drafts = editable,
                unresolvedOperations = operations.countAccount(prefix),
                unresolvedWork = operations.countWork(prefix),
            )
        }

    override suspend fun clearAccount(userId: String) {
        stored { drafts.deleteAccount(prefix(userId)) }
    }

    private fun prefix(userId: String) = if (userId == ALL_ACCOUNTS) "" else MemberScope.accountPrefix(userId)

    private companion object {
        /** Matches RememberedSession.UNKNOWN_ACCOUNT: an unreadable logout marker clears every account's drafts. */
        const val ALL_ACCOUNTS = "*"
    }
}

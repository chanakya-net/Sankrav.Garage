package com.sankrav.garage.core.db

/**
 * One account's membership in one workshop. Local records are keyed by [ownerKey] and [memberId] so a replacement
 * membership or another person on a shared phone can never read or inherit them.
 */
internal data class MemberScope(
    val userId: String,
    val workshopId: String,
    val memberId: String,
) {
    val ownerKey: String
        get() = "$userId:$workshopId"

    companion object {
        /** Prefix matching every workshop of one account. */
        fun accountPrefix(userId: String) = "$userId:"
    }
}

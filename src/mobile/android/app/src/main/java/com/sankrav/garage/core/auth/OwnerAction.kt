package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.WorkshopRole
import kotlinx.serialization.Serializable

/** Only a completed, installation-bound attempt can authorize one continuation. The draft lives in a separate sealed slot. */
@Serializable
internal class OwnerAction(
    val userId: String,
    val requestKey: String? = null,
    val workshopId: String? = null,
    val memberId: String? = null,
    val priorReturnDigest: String? = null,
) {
    fun matches(response: AuthSessionResponse): Boolean {
        if (!response.ownerVerified || response.user.id != userId) return false
        if (requestKey != null) return response.workshops.isEmpty() && response.activeWorkshop == null
        if (workshopId == null) return true
        return response.workshops.any { it.workshopId == workshopId && it.memberId == memberId && it.role == WorkshopRole.Owner }
    }

    override fun toString() = "OwnerAction"
}

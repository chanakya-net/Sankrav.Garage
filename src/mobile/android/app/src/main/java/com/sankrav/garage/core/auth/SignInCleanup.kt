package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.storage.SecretStore

/** Every sign-out drops an unfinished sign-in and the draft it was meant to continue. */
internal class SignInCleanup(
    private val store: SecretStore,
) : SessionParticipant {
    override suspend fun clearAccount(userId: String) {
        store.write(AuthRepository.PENDING, "")
        store.write(AuthRepository.EXPIRED, "")
        store.write(WorkshopRepository.OWNER_DRAFT, "")
    }
}

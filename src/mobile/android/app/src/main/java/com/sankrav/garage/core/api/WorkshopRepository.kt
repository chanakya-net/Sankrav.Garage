package com.sankrav.garage.core.api

import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.OwnerAction
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.StaleScope
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.UUID

internal class SetupCheck(
    val workshops: List<WorkshopSummary>,
    val pending: WorkshopProfileRequest?,
)

internal class WorkshopRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val store: SecretStore,
) {
    private val setupLock = Mutex()

    /** Before membership exists only the verified account can own a sealed setup request. */
    suspend fun pending(epoch: Long): WorkshopProfileRequest? =
        setupLock.withLock {
            val body = store.read(slot(setupUser(epoch))) ?: return@withLock null
            setupUser(epoch)
            api.decode<WorkshopProfileRequest>(body)
        }

    /** A known MFA refusal is editable. It is never confused with an ambiguous workshop creation. */
    suspend fun ownerDraft(epoch: Long): WorkshopProfileRequest? =
        setupLock.withLock {
            val user = setupUser(epoch)
            readDraft(user).also { setupUser(epoch) }
        }

    private suspend fun readDraft(user: String): WorkshopProfileRequest? {
        val raw = store.read(OWNER_DRAFT) ?: return null
        val draft = api.decode<OwnerDraft>(raw)
        if (draft.user == user && draft.expires > System.currentTimeMillis() &&
            draft.installation == store.read(AuthRepository.INSTALLATION)
        ) {
            return draft.request
        }
        store.write(OWNER_DRAFT, "")
        return null
    }

    /** Save the intended operation before launching Account. No Garage write has been sent yet. */
    suspend fun prepareOwner(
        epoch: Long,
        name: String,
        phone: String,
        address: String,
    ): OwnerAction =
        setupLock.withLock {
            val user = setupUser(epoch)
            val pending = store.read(slot(user))?.let { api.decode<WorkshopProfileRequest>(it) }
            val draft = pending ?: readDraft(user)
            val request =
                if (draft != null && draft.matches(name, phone, address)) {
                    draft
                } else {
                    if (pending != null) throw ProtocolFailure()
                    WorkshopProfileRequest(name.trim(), phone.trim(), address.trim(), UUID.randomUUID().toString())
                }
            saveDraft(user, request)
            setupUser(epoch)
            OwnerAction(user, request.requestKey)
        }

    private suspend fun saveDraft(
        user: String,
        request: WorkshopProfileRequest,
    ) {
        val installation = AuthRepository.installation(store)
        val draft = OwnerDraft(user, request, System.currentTimeMillis() + DRAFT_LIFETIME_MS, installation)
        store.write(OWNER_DRAFT, garageJson.encodeToString(draft))
    }

    private fun WorkshopProfileRequest.matches(
        name: String,
        phone: String,
        address: String,
    ) = this.name == name.trim() && this.phone == phone.trim() && this.address == address.trim()

    /** Freeze the exact JSON before the first write. An empty membership list cannot rule out a delayed POST. */
    suspend fun create(
        epoch: Long,
        name: String,
        phone: String,
        address: String,
        requiredKey: String? = null,
    ): WorkshopDto =
        setupLock.withLock {
            val user = setupUser(epoch)
            val slot = slot(user)
            val prior = store.read(slot)
            val request = prior?.let { api.decode<WorkshopProfileRequest>(it) }
            if (request != null && !request.matches(name, phone, address)) {
                // A stale form must redisplay the saved details before staff can explicitly retry.
                throw ProtocolFailure()
            }
            val draft = readDraft(user)?.takeIf { it.matches(name, phone, address) }
            if (requiredKey != null && (request ?: draft)?.requestKey != requiredKey) throw ProtocolFailure()
            val encoded = draft?.let { garageJson.encodeToString(it) } ?: freeze(name, phone, address)
            val body = prior ?: encoded.also { store.write(slot, it) }
            store.write(OWNER_DRAFT, "")
            val response = attempt(epoch, body, slot, fresh = prior == null)
            if (response.session.user.id != user || response.workshop.id.isBlank() ||
                response.session.activeWorkshop?.workshopId != response.workshop.id
            ) {
                throw ProtocolFailure()
            }
            session.install(response.session, session.remembered, expectedEpoch = epoch)
            forgetConfirmed(slot)
            response.workshop
        }

    private fun freeze(
        name: String,
        phone: String,
        address: String,
    ): String {
        val request = WorkshopProfileRequest(name.trim(), phone.trim(), address.trim(), UUID.randomUUID().toString())
        return garageJson.encodeToString(WorkshopProfileRequest.serializer(), request)
    }

    /** A refused retry says nothing about a prior send. Only retire an unserved first attempt. */
    private suspend fun attempt(
        epoch: Long,
        body: String,
        slot: String,
        fresh: Boolean,
    ): CreateWorkshopResponse =
        try {
            send(epoch, body)
        } catch (failure: ApiFailure) {
            if (fresh && failure.code == "second-factor-needed") {
                saveDraft(setupUser(epoch), api.decode<WorkshopProfileRequest>(body))
            }
            if (fresh && failure.unserved()) store.write(slot, "")
            throw failure
        } catch (failure: NetworkFailure) {
            if (fresh && !failure.mayHaveReachedServer) store.write(slot, "")
            throw failure
        }

    private suspend fun send(
        epoch: Long,
        body: String,
    ): CreateWorkshopResponse =
        session.write(epoch) { token ->
            val response = api.exchange(ApiCall(Verb.Post, "workshops", token, JsonBody(body)))
            if (response.status != HTTP_CREATED && response.status != HTTP_OK) throw ProtocolFailure()
            api.decode<CreateWorkshopResponse>(response.body)
        }

    private fun ApiFailure.unserved() =
        (status in 400..499 && status !in setOf(408, 425) && code != KEY_CONFLICT) ||
            identityUnavailable || (status == 503 && code == "RateLimit.Unavailable")

    /** A conflict proves a prior commit. A removed creator can start fresh after checking their memberships. */
    suspend fun reconcile(
        epoch: Long,
        keyConflict: Boolean,
    ): SetupCheck =
        setupLock.withLock {
            val user = setupUser(epoch)
            val me = session.read(epoch) { token -> api.get<CurrentStaffResponse>("auth/me", token) }
            if (me.user.id != user) throw ProtocolFailure()
            val slot = slot(user)
            val request = store.read(slot)?.let { api.decode<WorkshopProfileRequest>(it) }
            setupUser(epoch)
            if (keyConflict || me.workshops.any { it.name.trim().equals(request?.name, ignoreCase = true) }) {
                store.write(slot, "")
                SetupCheck(me.workshops, null)
            } else {
                SetupCheck(me.workshops, request)
            }
        }

    private suspend fun forgetConfirmed(slot: String) {
        try {
            store.write(slot, "")
        } catch (_: StorageFailure) {
            // Already active. The same account must reconcile any surviving record before a new setup.
        }
    }

    suspend fun get(workspace: Workspace): WorkshopDto =
        session.read(workspace.epoch) { token ->
            api.get<WorkshopDto>("workshops/${workspace.workshop.workshopId}", token)
        }

    private fun setupUser(epoch: Long): String {
        val setup = session.state.value as? SessionState.NeedsWorkshopSetup ?: throw StaleScope()
        if (setup.epoch != epoch) throw StaleScope()
        return setup.account.user.id
    }

    private fun slot(user: String) = "workshop-create-" + UUID.nameUUIDFromBytes(user.encodeToByteArray())

    @kotlinx.serialization.Serializable
    private class OwnerDraft(
        val user: String,
        val request: WorkshopProfileRequest,
        val expires: Long,
        val installation: String? = null,
    )

    companion object {
        const val OWNER_DRAFT = "workshop-owner-draft"
        private const val DRAFT_LIFETIME_MS = 900_000L
        const val KEY_CONFLICT = "Workshop.RequestKeyReused"
    }
}

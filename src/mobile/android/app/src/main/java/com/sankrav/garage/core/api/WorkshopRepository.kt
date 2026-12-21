package com.sankrav.garage.core.api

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
            val raw = store.read(OWNER_DRAFT) ?: return@withLock null
            val draft = api.decode<OwnerDraft>(raw)
            setupUser(epoch)
            if (draft.user == user && draft.expires > System.currentTimeMillis()) return@withLock draft.request
            store.write(OWNER_DRAFT, "")
            null
        }

    /** Freeze the exact JSON before the first write. An empty membership list cannot rule out a delayed POST. */
    suspend fun create(
        epoch: Long,
        name: String,
        phone: String,
        address: String,
    ): WorkshopDto =
        setupLock.withLock {
            val user = setupUser(epoch)
            val slot = slot(user)
            val prior = store.read(slot)
            val request = prior?.let { api.decode<WorkshopProfileRequest>(it) }
            if (request != null && (request.name != name.trim() || request.phone != phone.trim() || request.address != address.trim())) {
                // A stale form must redisplay the saved details before staff can explicitly retry.
                throw ProtocolFailure()
            }
            store.write(OWNER_DRAFT, "")
            val body = prior ?: freeze(name, phone, address).also { store.write(slot, it) }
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
                val expires = System.currentTimeMillis() + DRAFT_LIFETIME_MS
                val draft = OwnerDraft(setupUser(epoch), api.decode<WorkshopProfileRequest>(body), expires)
                store.write(OWNER_DRAFT, garageJson.encodeToString(draft))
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
    )

    companion object {
        const val OWNER_DRAFT = "workshop-owner-draft"
        private const val DRAFT_LIFETIME_MS = 900_000L
        const val KEY_CONFLICT = "Workshop.RequestKeyReused"
    }
}

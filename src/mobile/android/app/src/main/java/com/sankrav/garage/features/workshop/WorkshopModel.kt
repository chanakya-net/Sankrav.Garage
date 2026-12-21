package com.sankrav.garage.features.workshop

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.WorkshopProfileRequest
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.auth.OwnerAction
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.storage.StorageFailure
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.Clock
import java.time.Duration
import java.time.Instant

internal enum class SetupField {
    Name,
    Phone,
    Address,
}

/** Where workshop creation stands. Only [Editing] and [NotFound] allow a create. */
internal enum class SetupOutcome {
    Editing,

    /** A create may have reached the server; the account's memberships are being reloaded. The form is frozen. */
    Checking,

    /** The outcome is still unknown and the reload failed: only Check again is offered. */
    Unconfirmed,

    /** No membership yet. A pending request can only be retried with its saved details. */
    NotFound,
}

/** [selecting] is the workshop being activated; every other row is disabled until the session settles. */
internal data class WorkshopUiState(
    val busy: Boolean = false,
    val needsVerification: Boolean = false,
    val selecting: String? = null,
    val error: TextValue? = null,
    val switchError: TextValue? = null,
    val fieldErrors: Map<SetupField, TextValue> = emptyMap(),
    val outcome: SetupOutcome = SetupOutcome.Editing,
    val cooldownUntil: Instant? = null,
    val retry: Boolean = false,
) {
    val frozen: Boolean
        get() = outcome == SetupOutcome.Checking || outcome == SetupOutcome.Unconfirmed
}

/** Typed workshop details, as snapshot state so fields update synchronously. */
@Stable
internal class SetupForm {
    var name by mutableStateOf("")
    var phone by mutableStateOf("")
    var address by mutableStateOf("")

    fun restore(request: WorkshopProfileRequest) {
        name = request.name
        phone = request.phone
        address = request.address
    }

    fun clear() {
        name = ""
        phone = ""
        address = ""
    }
}

/**
 * Workshop setup (screen 5) and selection or switching (screen 6). A successful create installs its nested session.
 * An existing membership is activated through the session coordinator's serialized refresh.
 *
 * Check memberships after an uncertain create before offering a retry. [saved] keeps the UI frozen across recreation.
 * The repository keeps the account's key independently, even if Android discards this task's saved state.
 */
internal class WorkshopModel(
    private val workshops: WorkshopRepository,
    private val session: SessionCoordinator,
    private val saved: SavedStateHandle,
    private val clock: Clock = Clock.systemUTC(),
    private val verifyOwner: suspend (OwnerAction) -> Unit = { throw ProtocolFailure() },
) : ViewModel() {
    val form = SetupForm()
    private val mutable = MutableStateFlow(WorkshopUiState(outcome = resumedOutcome(), needsVerification = !session.ownerVerified))
    val state: StateFlow<WorkshopUiState> = mutable.asStateFlow()
    private var attempt = 0L
    private var setupOwner: String? = null

    /** Creates the first workshop for the setup state at [epoch]; the nested session activates it. */
    fun create(
        epoch: Long,
        requiredKey: String? = null,
    ) {
        if (createBlocked()) return
        val errors =
            listOfNotNull(
                required(SetupField.Name, form.name, NAME_MAX),
                required(SetupField.Phone, form.phone, PHONE_MAX),
                required(SetupField.Address, form.address, ADDRESS_MAX),
            ).toMap()
        mutable.update { it.copy(fieldErrors = errors, error = null) }
        if (errors.isNotEmpty()) return
        val userId = setupUser() ?: return
        setupOwner = userId
        if (!session.ownerVerified) {
            if (requiredKey == null) guideSetup(epoch) else ownerRetry()
            return
        }
        val ticket = ++attempt
        // Marked before sending: if the process dies mid-request, the restart must not offer a blind repeat.
        saved[UNRESOLVED] = userId
        mutable.update { it.copy(busy = true) }
        viewModelScope.launch {
            val failure =
                try {
                    workshops.create(epoch, form.name, form.phone, form.address, requiredKey)
                    null
                } catch (failure: GarageFailure) {
                    failure
                }
            if (ticket != attempt || failure == null) return@launch
            createFailed(failure, epoch, requiredKey != null)
        }
    }

    private fun createFailed(
        failure: GarageFailure,
        epoch: Long,
        resumed: Boolean,
    ) {
        if (!resumed && failure.needsMfa()) {
            saved.remove<String>(UNRESOLVED)
            guideSetup(epoch)
            return
        }
        if (failure is ApiFailure && failure.status == CONFLICT && failure.code == WorkshopRepository.KEY_CONFLICT) {
            return check(epoch, keyConflict = true)
        }
        if (ambiguous(failure)) return check(epoch)
        saved.remove<String>(UNRESOLVED)
        mutable.update {
            it.copy(
                busy = false,
                outcome = SetupOutcome.Editing,
                error = failureText(failure),
                cooldownUntil = cooldown(failure),
            )
        }
    }

    private fun GarageFailure.needsMfa() = this is ApiFailure && status == FORBIDDEN && code == "second-factor-needed"

    private fun ownerRetry() {
        mutable.update {
            it.copy(busy = false, needsVerification = !session.ownerVerified, error = TextValue.Resource(R.string.sso_owner_retry))
        }
    }

    private fun createBlocked(): Boolean {
        val current = mutable.value
        return current.busy || current.frozen || current.cooldownUntil?.isAfter(clock.instant()) == true
    }

    private fun guideSetup(epoch: Long) {
        val ticket = ++attempt
        mutable.update { it.copy(busy = true) }
        viewModelScope.launch {
            try {
                val action = workshops.prepareOwner(epoch, form.name, form.phone, form.address)
                if (ticket == attempt) verifyOwner(action)
            } catch (failure: GarageFailure) {
                if (ticket == attempt) mutable.update { it.copy(error = failureText(failure)) }
            } finally {
                if (ticket == attempt) mutable.update { it.copy(busy = false) }
            }
        }
    }

    /** Reloads the account's memberships after an unknown outcome; the only action while [SetupOutcome.Unconfirmed]. */
    fun checkAgain(epoch: Long) {
        val current = mutable.value
        if (current.busy || current.outcome != SetupOutcome.Unconfirmed) return
        check(epoch)
    }

    /** Activates [workshopId]. Choosing the workshop already active does nothing. Duplicate taps are ignored. */
    fun select(
        workshopId: String,
        activeId: String?,
        resumed: Boolean = false,
    ) {
        if (mutable.value.busy || workshopId == activeId) return
        val ticket = ++attempt
        val login = session.loginId
        mutable.update { it.copy(busy = true, selecting = workshopId, error = null) }
        viewModelScope.launch {
            try {
                activateOrGuide(workshopId, login, resumed)
                if (ticket == attempt) mutable.update { it.copy(busy = false, selecting = null) }
            } catch (failure: GarageFailure) {
                // The previous workspace resumed under a new epoch, so this message outlives the reset.
                if (login != session.loginId) return@launch
                mutable.update { it.copy(busy = false, selecting = null, switchError = failureText(failure)) }
            }
        }
    }

    private suspend fun activateOrGuide(
        id: String,
        login: String?,
        resumed: Boolean,
    ) {
        val owner = session.ownerSelection(id)
        if (owner != null && !resumed) return verifyOwner(owner)
        try {
            session.selectWorkshop(id)
        } catch (failure: ApiFailure) {
            if (resumed || !failure.needsMfa() || login != session.loginId) throw failure
            val target = session.ownerSelection(id, refused = true) ?: throw failure
            verifyOwner(target)
        }
    }

    fun switchErrorShown() {
        mutable.update { it.copy(switchError = null) }
    }

    /**
     * The account or workspace changed: drop typed details and any late result. An unresolved create survives for the
     * same person still in setup (a failed switch republishes it); a workshop now active or a new sign-in, whose
     * session lists the server's memberships afresh, resolves it.
     */
    fun reset(signedOut: Boolean = false) {
        attempt++
        val unresolved = saved.get<String>(UNRESOLVED)
        val keep =
            !signedOut && unresolved != null &&
                when (val next = session.state.value) {
                    is SessionState.NeedsWorkshopSetup -> next.account.user.id == unresolved
                    is SessionState.Locked, SessionState.Restoring -> true
                    else -> false
                }
        if (!keep) saved.remove<String>(UNRESOLVED)
        if (!keep && (signedOut || setupOwner == null || setupOwner != setupUser())) {
            setupOwner = null
            form.clear()
        }
        mutable.value =
            WorkshopUiState(
                outcome = if (keep) SetupOutcome.Unconfirmed else SetupOutcome.Editing,
                needsVerification = !session.ownerVerified,
            )
        if (!signedOut) resumeVerifiedAction()
    }

    private fun resumeVerifiedAction() {
        val state = session.state.value
        val action = session.takeOwnerAction()
        if (state is SessionState.NeedsWorkshopSetup) {
            restorePending(state.epoch, action?.requestKey)
        } else if (action?.workshopId != null) {
            val active = (state as? SessionState.Active)?.workspace?.workshop?.workshopId
            select(action.workshopId, active, resumed = true)
        }
    }

    private fun restorePending(
        epoch: Long,
        requiredKey: String?,
    ) {
        val ticket = ++attempt
        mutable.update { it.copy(busy = true) }
        viewModelScope.launch {
            val request =
                try {
                    val pending = workshops.pending(epoch)
                    val draft = if (pending == null) workshops.ownerDraft(epoch) else null
                    if (ticket == attempt && draft != null) {
                        form.restore(draft)
                        setupOwner = setupUser()
                        if (draft.requestKey == requiredKey) {
                            mutable.value = WorkshopUiState()
                            create(epoch, requiredKey)
                            return@launch
                        }
                    }
                    pending
                } catch (_: GarageFailure) {
                    if (ticket == attempt) mutable.update { it.copy(busy = false, outcome = SetupOutcome.Unconfirmed) }
                    return@launch
                }
            if (ticket != attempt) return@launch
            if (request != null) {
                form.restore(request)
                mutable.update { it.copy(busy = false, outcome = SetupOutcome.Unconfirmed, retry = true) }
            } else if (requiredKey != null) {
                ownerRetry()
            } else {
                mutable.update { it.copy(busy = false) }
            }
        }
    }

    private fun check(
        epoch: Long,
        keyConflict: Boolean = false,
    ) {
        val ticket = ++attempt
        mutable.update { it.copy(busy = true, outcome = SetupOutcome.Checking, error = null) }
        viewModelScope.launch {
            val found =
                try {
                    workshops.reconcile(epoch, keyConflict)
                } catch (_: GarageFailure) {
                    null
                }
            if (ticket != attempt) return@launch
            when {
                found == null -> {
                    mutable.update { it.copy(busy = false, outcome = SetupOutcome.Unconfirmed) }
                }

                found.workshops.isEmpty() -> {
                    found.pending?.let(form::restore)
                    mutable.update { it.copy(busy = false, outcome = SetupOutcome.NotFound, retry = found.pending != null) }
                }

                else -> {
                    activate(pick(found.workshops), ticket)
                }
            }
        }
    }

    /** The workshop exists after all: open it through the normal serialized switch, never by creating another. */
    private suspend fun activate(
        workshop: WorkshopSummary,
        ticket: Long,
    ) {
        try {
            session.selectWorkshop(workshop.workshopId)
        } catch (_: GarageFailure) {
            if (ticket == attempt) mutable.update { it.copy(busy = false, outcome = SetupOutcome.Unconfirmed) }
        }
    }

    private fun pick(found: List<WorkshopSummary>): WorkshopSummary {
        val name = form.name.trim()
        return found.firstOrNull { it.name.trim().equals(name, ignoreCase = true) } ?: found.first()
    }

    private fun setupUser(): String? = (session.state.value as? SessionState.NeedsWorkshopSetup)?.account?.user?.id

    private fun resumedOutcome() = if (saved.get<String>(UNRESOLVED) != null) SetupOutcome.Unconfirmed else SetupOutcome.Editing

    /**
     * True when the server may have created the workshop: the connection was made but no answer arrived, the reply was
     * malformed, a gateway or server error other than an explicit rate-limit refusal, or the workshop was created but
     * the session it returned could not be kept.
     */
    private fun ambiguous(failure: Exception): Boolean =
        when (failure) {
            is NetworkFailure -> failure.mayHaveReachedServer
            is ApiFailure -> failure.status in UNCERTAIN_STATUSES || (failure.status >= SERVER_ERROR && !failure.unserved())
            is ProtocolFailure, is StorageFailure -> true
            else -> false
        }

    private fun ApiFailure.unserved() = identityUnavailable || code == UNAVAILABLE_CODE

    private fun cooldown(failure: Exception): Instant? {
        val api = failure as? ApiFailure ?: return null
        if (api.status != TOO_MANY && !api.unserved()) return null
        return api.retryAt ?: clock.instant().plus(DEFAULT_COOLDOWN)
    }

    private fun required(
        field: SetupField,
        value: String,
        max: Int,
    ): Pair<SetupField, TextValue>? =
        when {
            value.isBlank() -> field to TextValue.Resource(R.string.error_field_required)
            value.trim().length > max -> field to TextValue.Resource(R.string.validation_too_long, listOf(max.toString()))
            else -> null
        }

    private fun failureText(failure: Exception): TextValue =
        TextValue.Resource(
            when (failure) {
                is ApiFailure -> ErrorText.forFailure(failure.code, failure.status)
                is NetworkFailure -> R.string.error_network_unreachable
                else -> R.string.error_generic
            },
        )

    private companion object {
        const val NAME_MAX = 200
        const val PHONE_MAX = 32
        const val ADDRESS_MAX = 500
        val UNCERTAIN_STATUSES = setOf(408, 425)
        const val CONFLICT = 409
        const val FORBIDDEN = 403
        const val TOO_MANY = 429
        const val SERVER_ERROR = 500
        const val UNAVAILABLE_CODE = "RateLimit.Unavailable"
        const val UNRESOLVED = "workshop.create.unresolved"
        val DEFAULT_COOLDOWN: Duration = Duration.ofSeconds(30)
    }
}

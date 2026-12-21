package com.sankrav.garage.features.staff

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.WorkshopDto
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.documents.DocumentSettingsDto
import com.sankrav.garage.core.favourites.FavouriteModel
import com.sankrav.garage.core.staff.MembershipStatus
import com.sankrav.garage.core.staff.StaffInvitationDto
import com.sankrav.garage.core.staff.StaffRepository
import com.sankrav.garage.core.staff.WorkSettingsDto
import com.sankrav.garage.core.staff.WorkshopMemberDto
import com.sankrav.garage.core.text.ErrorText
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch

/**
 * Screen 16, Owner only. Each save sends one section; a failed save keeps the typed values. A 403 means the role
 * changed: the model clears itself and refreshes the workspace so the Owner controls disappear.
 */
internal class StaffModel(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) : ViewModel() {
    var state by mutableStateOf(StaffState())
        private set
    private var repository: StaffRepository? = null
    private var task: Job? = null
    private var cooldown: Job? = null
    val favourites = FavouriteModel(api, session, viewModelScope) { repository?.takeIf(::current)?.let(::roleLost) }

    fun reset() {
        task?.cancel()
        cooldown?.cancel()
        favourites.reset()
        repository = null
        state = StaffState()
    }

    fun bind(workspace: Workspace) {
        if (workspace.role != WorkshopRole.Owner) return reset()
        if (repository?.workspace?.epoch == workspace.epoch) return
        reset()
        repository = StaffRepository(api, session, workspace)
        favourites.bind(workspace)
        state = StaffState(epoch = workspace.epoch)
        reload()
    }

    private fun current(repo: StaffRepository) =
        repository === repo && (session.state.value as? SessionState.Active)?.workspace?.epoch == repo.workspace.epoch

    val self get() = repository?.workspace?.user?.id

    fun select(section: StaffSection) {
        state = state.copy(section = section, open = true, notice = null, error = null)
        if (section == StaffSection.Favourites) favourites.open(read = !coolingDown(state.retryAt))
    }

    /** Phone only: from a section back to the hub. */
    fun back() {
        state = state.copy(open = false, notice = null, error = null)
    }

    fun edit(forms: StaffForms) {
        if (!state.busy) state = state.copy(forms = forms)
    }

    fun reload() =
        launchTask(loading = true) { repo ->
            coroutineScope {
                val members = async { repo.members() }
                val invitations = async { repo.invitations() }
                val profile = async { repo.profile() }
                val documents = async { repo.documentSettings() }
                val work = async { repo.workSettings() }
                loaded(repo, members.await(), invitations.await(), profile.await(), documents.await(), work.await())
            }
        }

    private fun loaded(
        repo: StaffRepository,
        members: List<WorkshopMemberDto>,
        invitations: List<StaffInvitationDto>,
        profile: WorkshopDto,
        documents: DocumentSettingsDto,
        work: WorkSettingsDto,
    ) {
        if (!current(repo)) return
        val forms =
            state.forms.copy(
                ageing = profile.jobAgeingDays.toString(),
                linkDays = documents.linkDefaultDays.toString(),
                deleteDefault = documents.deleteAfterDeliveryDefault,
                deleteDays = documents.deleteAfterDeliveryDays.toString(),
                approvalDays = work.approvalLinkDays.toString(),
                hidePrices = work.hidePricesFromMechanics,
            )
        state =
            state.copy(
                members = sorted(members),
                invitations = invitations,
                profile = profile,
                documents = documents,
                work = work,
                forms = forms,
                loadFailed = false,
            )
    }

    fun invite() {
        val forms = state.forms
        if (!forms.inviteValid) return
        launchTask { repo ->
            state = state.copy(inviteUnconfirmed = false)
            try {
                val invitation = repo.invite(forms.inviteEmail.trim(), forms.inviteRole)
                if (!current(repo)) return@launchTask
                state =
                    state.copy(
                        invitations = state.invitations + invitation,
                        forms = state.forms.copy(inviteEmail = ""),
                        notice = R.string.staff_invite_sent,
                    )
            } catch (failure: GarageFailure) {
                if (!uncertain(failure) || !current(repo)) throw failure
                // The invitation may exist. The warning stays even if the list cannot be read; the owner decides.
                state = state.copy(inviteUnconfirmed = true)
                // Inside a Retry-After nothing is sent, not even the check; the reload after it shows the list.
                if (coolingDown((failure as? ApiFailure)?.retryAt)) throw failure
                val invitations = repo.invitations()
                if (current(repo)) state = state.copy(invitations = invitations)
            }
        }
    }

    fun withdraw(invitation: StaffInvitationDto) {
        launchTask { repo ->
            repo.withdraw(invitation.id)
            if (current(repo)) state = state.copy(invitations = state.invitations - invitation)
        }
    }

    fun changeRole(
        member: WorkshopMemberDto,
        role: WorkshopRole,
    ) {
        if (member.role == role || member.staffUserId == self || state.lastOwner(member)) return
        launchTask { repo ->
            val updated = refreshOnRejection(repo) { repo.changeRole(member.memberId, role) }
            if (!current(repo)) return@launchTask
            val members = state.members?.map { if (it.memberId == updated.memberId) updated else it }
            state = state.copy(members = members?.let(::sorted), notice = R.string.staff_role_changed)
        }
    }

    fun askRemove(member: WorkshopMemberDto) {
        if (member.staffUserId == self || state.lastOwner(member) || state.busy) return
        state = state.copy(removing = member, notice = null)
    }

    fun dismissRemove() {
        state = state.copy(removing = null)
    }

    fun remove() {
        val member = state.removing ?: return
        launchTask { repo ->
            state = state.copy(removing = null)
            refreshOnRejection(repo) { repo.remove(member.memberId) }
            if (!current(repo)) return@launchTask
            // The 204 is the answer. Show it now; the re-read only adds what the server knows (removedAt, other edits).
            val members = state.members?.map { if (it.memberId == member.memberId) it.copy(status = MembershipStatus.Removed) else it }
            state = state.copy(members = members, notice = R.string.staff_member_removed)
            refreshMembers(repo)
        }
    }

    /**
     * A rejected member change (another Owner already removed them, made someone else Owner, or the member is gone)
     * means the rows on screen are stale. Re-read them, then report the original rejection.
     */
    private suspend fun <T> refreshOnRejection(
        repo: StaffRepository,
        block: suspend () -> T,
    ): T =
        try {
            block()
        } catch (failure: GarageFailure) {
            val api = failure as? ApiFailure
            if (api?.status != FORBIDDEN && !coolingDown(api?.retryAt)) refreshMembers(repo)
            throw failure
        }

    /** Best effort, except that a lost role or a Retry-After still applies: those propagate to [failed]. */
    private suspend fun refreshMembers(repo: StaffRepository) {
        try {
            val members = repo.members()
            if (current(repo)) state = state.copy(members = sorted(members))
        } catch (failure: GarageFailure) {
            val api = failure as? ApiFailure
            if (api?.status == FORBIDDEN || coolingDown(api?.retryAt)) throw failure
            // Otherwise the message already chosen stands; the next reload reads the list again.
        }
    }

    private fun sorted(members: List<WorkshopMemberDto>) =
        members.sortedWith(compareBy({ it.role.ordinal }, { it.displayName.lowercase() }))

    fun saveAgeing() {
        if (state.profile == null || !state.forms.ageingValid) return
        val days =
            state.forms.ageing
                .trim()
                .toInt()
        launchTask { repo ->
            // The PATCH carries the whole profile. Read the latest first so another edit to name, phone or address survives.
            val latest = repo.profile()
            if (!current(repo)) return@launchTask
            state = state.copy(profile = latest)
            val saved = repo.saveAgeing(latest, days)
            if (current(repo)) state = state.copy(profile = saved, notice = R.string.staff_ageing_saved)
        }
    }

    fun saveDocuments() {
        val forms = state.forms
        if (!forms.documentsValid) return
        val settings = forms.documentSettings()
        launchTask { repo ->
            val saved = repo.saveDocumentSettings(settings)
            if (current(repo)) state = state.copy(documents = saved, notice = R.string.staff_doc_settings_saved)
        }
    }

    fun saveWork() {
        val forms = state.forms
        if (!forms.workValid) return
        val settings = forms.workSettings()
        launchTask { repo ->
            val saved = repo.saveWorkSettings(settings)
            if (current(repo)) state = state.copy(work = saved, notice = R.string.staff_work_settings_saved)
        }
    }

    /** Clears [notice] only if it is still the one showing, so a newer notice is never lost. */
    fun noticeShown(notice: Int) {
        if (state.notice == notice) state = state.copy(notice = null)
    }

    /** Pull to refresh: the open section's own data. */
    fun refresh() {
        if (coolingDown(state.retryAt)) return
        if (state.section == StaffSection.Favourites) favourites.reload() else reload()
    }

    private fun launchTask(
        loading: Boolean = false,
        block: suspend (StaffRepository) -> Unit,
    ) {
        val repo = repository ?: return
        if (!current(repo) || state.busy || coolingDown(state.retryAt)) return
        state = state.copy(busy = true, loading = loading, error = null, notice = null)
        task =
            viewModelScope.launch {
                try {
                    block(repo)
                } catch (failure: GarageFailure) {
                    if (current(repo)) failed(repo, failure)
                } finally {
                    if (current(repo)) state = state.copy(busy = false, loading = false)
                }
            }
    }

    private fun failed(
        repo: StaffRepository,
        failure: GarageFailure,
    ) {
        val api = failure as? ApiFailure
        if (api?.status == FORBIDDEN) return roleLost(repo)
        state =
            state.copy(
                error = ErrorText.forFailure(api?.code, api?.status, failure is NetworkFailure),
                loadFailed = state.members == null,
            )
        val until = api?.retryAt ?: return
        if (!coolingDown(until)) return
        state = state.copy(retryAt = until)
        cooldown?.cancel()
        cooldown =
            viewModelScope.launch {
                waitFor(until.plusMillis(1))
                if (current(repo)) state = state.copy(retryAt = null)
            }
    }

    /** The server no longer treats this person as Owner. Re-reading the workspace hides the destination. */
    private fun roleLost(repo: StaffRepository) {
        val workshopId = repo.workspace.workshop.workshopId
        reset()
        viewModelScope.launch {
            try {
                session.selectWorkshop(workshopId)
            } catch (_: GarageFailure) {
                // The session keeps its current scope; the next request reports the same denial.
            }
        }
    }

    /** Whether an unkeyed write may have happened. A rate-limit reply is a definite rejection, whatever its status. */
    private fun uncertain(failure: GarageFailure) =
        when (failure) {
            is ApiFailure -> {
                val limited = failure.status == TOO_MANY || failure.code?.startsWith(RATE_LIMIT) == true
                !limited && !failure.identityUnavailable && (failure.status >= SERVER_ERROR || failure.status in UNCERTAIN)
            }

            is NetworkFailure -> {
                failure.mayHaveReachedServer
            }

            else -> {
                true
            }
        }

    override fun onCleared() = reset()

    private companion object {
        const val FORBIDDEN = 403
        const val SERVER_ERROR = 500
        const val TOO_MANY = 429
        const val RATE_LIMIT = "RateLimit."
        val UNCERTAIN = setOf(408, 425)
    }
}

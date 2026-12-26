package com.sankrav.garage.features.documents

import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.documents.DocumentLinkDto
import com.sankrav.garage.core.documents.DocumentRepository
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentVersionDto
import com.sankrav.garage.core.documents.LinkRequest
import com.sankrav.garage.core.documents.ShareSelections
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import java.time.Instant
import java.util.UUID

/**
 * Customer links for [model]'s job (SPEC 4.6). Only the creation reply holds the URL. An uncertain creation never
 * retries: staff reconcile against the list first. A copy or a confirmed share target is recorded; a dismissed chooser
 * is not.
 */
internal class DocumentLinks(
    private val model: DocumentsModel,
    private val scope: CoroutineScope,
) {
    init {
        scope.launch { ShareSelections.selected.collect(::selected) }
    }

    fun open(version: DocumentVersionDto) {
        if (model.state.busy) return
        val draft = defaults(version) ?: return
        model.state = model.state.copy(sheet = DocumentSheet.Share(draft), error = null, notice = null)
    }

    /** The address shown when Share was tapped must still match after freezing the receipt. */
    suspend fun offer(
        version: DocumentVersionDto,
        repo: DocumentRepository,
        recipient: String?,
        launchChooser: Boolean = true,
    ) {
        val draft = defaults(version) ?: return
        val expected = recipient?.trim()?.ifEmpty { null }
        if (draft.valid && draft.savedEmail == expected) {
            createLink(repo, draft, launchChooser = launchChooser, fallbackToSheet = draft.email.isBlank())
        } else {
            model.state = model.state.copy(sheet = DocumentSheet.Share(draft), error = null, notice = null)
        }
    }

    private fun defaults(version: DocumentVersionDto): LinkDraft? {
        val documents = model.state.documents ?: return null
        val job = model.detail ?: return null
        if (!model.desk) return null
        val defaults = documents.linkDefaults
        val saved = job.customerEmail?.trim()?.takeIf { it.isNotEmpty() }
        return LinkDraft(
            version = version,
            email = saved.orEmpty(),
            savedEmail = saved,
            saveToCustomer = !job.workStatus.workLocked,
            days = defaults.linkDefaultDays.toString(),
            deleteAfterDelivery = defaults.deleteAfterDeliveryDefault,
            deleteDays = defaults.deleteAfterDeliveryDays.toString(),
        )
    }

    fun edit(draft: LinkDraft) {
        val sheet = model.state.sheet as? DocumentSheet.Share ?: return
        if (model.state.busy || sheet.draft.version.id != draft.version.id) return
        model.state = model.state.copy(sheet = DocumentSheet.Share(draft))
    }

    fun create() {
        val draft = (model.state.sheet as? DocumentSheet.Share)?.draft ?: return
        model.launchTask { repo -> createLink(repo, draft, launchChooser = false) }
    }

    private suspend fun createLink(
        repo: DocumentRepository,
        draft: LinkDraft,
        launchChooser: Boolean,
        fallbackToSheet: Boolean = false,
    ) {
        val job = model.detail ?: return
        if (!draft.valid || !model.desk) return
        val saveEmail = draft.saveToCustomer && draft.emailChanged && !job.workStatus.workLocked
        val email = draft.email.trim().ifEmpty { null }
        val request =
            LinkRequest(
                recipientEmail = email,
                expiresInDays = draft.days.trim().toInt(),
                deleteAfterDeliveryDays = if (draft.deleteAfterDelivery) draft.deleteDays.trim().toInt() else null,
                saveEmailToCustomer = saveEmail,
            )
        model.state = model.state.copy(error = null, notice = null, reconcileLinks = false)
        val link = sendLink(repo, draft, request, fallbackToSheet && email == null) ?: return
        if (!model.current(repo)) return
        val chooser = launchChooser && !link.linkSentByWhatsApp
        val created = CreatedLink(draft.version, link, UUID.randomUUID().toString(), launchChooser = chooser)
        model.state = model.state.copy(sheet = DocumentSheet.Created(created), notice = R.string.documents_link_created, noticeArg = null)
        if (saveEmail) model.host?.customerChanged?.invoke()
        refreshQuietly(repo)
    }

    private suspend fun sendLink(
        repo: DocumentRepository,
        draft: LinkDraft,
        request: LinkRequest,
        fallbackToSheet: Boolean,
    ): com.sankrav.garage.core.documents.CreatedLinkDto? =
        try {
            repo.createLink(draft.version.id, request)
        } catch (failure: GarageFailure) {
            if (fallbackToSheet && (failure as? ApiFailure)?.code == "DocumentLink.EmailRequired") {
                if (model.current(repo)) {
                    model.state = model.state.copy(sheet = DocumentSheet.Share(draft), error = null, notice = null)
                }
                null
            } else if (!model.current(repo) || !uncertain(failure)) {
                throw failure
            } else {
                reconcile(repo, failure)
                null
            }
        }

    fun takeChooser(token: String): Boolean {
        val created = (model.state.sheet as? DocumentSheet.Created)?.created ?: return false
        if (created.token != token || !created.launchChooser) return false
        updateCreated(created.copy(launchChooser = false))
        return true
    }

    /**
     * The reply was lost: show the server's list and let staff decide. Nothing is sent again automatically. A server
     * that asked for a pause gets it; staff refresh the list once the countdown ends.
     */
    private suspend fun reconcile(
        repo: DocumentRepository,
        failure: GarageFailure,
    ) {
        model.state = model.state.copy(sheet = null, reconcileLinks = true, error = R.string.documents_link_unconfirmed)
        val retryAt = (failure as? ApiFailure)?.retryAt
        if (coolingDown(retryAt)) model.cool(repo, retryAt) else refreshQuietly(repo)
    }

    private suspend fun refreshQuietly(repo: DocumentRepository) {
        try {
            model.fetch(repo, withPhotos = false)
        } catch (_: GarageFailure) {
            if (model.current(repo)) model.state = model.state.copy(loadFailed = model.state.documents == null)
        }
    }

    private fun uncertain(failure: GarageFailure): Boolean =
        when (failure) {
            is ApiFailure -> failure.status >= SERVER_ERROR || failure.status in setOf(TIMEOUT, TOO_EARLY)
            is NetworkFailure -> failure.mayHaveReachedServer
            else -> true
        }

    /** The token for the chooser callback of the link on screen, or null when no link is open. */
    fun shareToken(): String? = (model.state.sheet as? DocumentSheet.Created)?.created?.token

    fun shareFailed() {
        model.state = model.state.copy(error = R.string.documents_share_unavailable, notice = null, noticeArg = null)
    }

    private fun selected(token: String) {
        val created = (model.state.sheet as? DocumentSheet.Created)?.created ?: return
        if (created.token == token) record(created, CHANNEL_SHARE)
    }

    fun copied(launched: Boolean) {
        val created = (model.state.sheet as? DocumentSheet.Created)?.created ?: return
        if (!launched) {
            model.state = model.state.copy(error = R.string.documents_copy_failed, notice = null, noticeArg = null)
            return
        }
        model.state = model.state.copy(notice = R.string.documents_link_copied, noticeArg = null, error = null)
        record(created, CHANNEL_COPY)
    }

    /** Records an actual copy or share once per channel for this link; neither proves the customer received it. */
    private fun record(
        created: CreatedLink,
        channel: String,
    ) {
        val repo = model.repository ?: return
        if (channel in created.recorded) return
        updateCreated(created.copy(recorded = created.recorded + channel))
        scope.launch {
            try {
                repo.shared(created.link.id, channel)
            } catch (failure: GarageFailure) {
                if (!model.current(repo) || model.lost(failure)) return@launch
                model.state = model.state.copy(error = model.message(failure), notice = null, noticeArg = null)
                model.cool(repo, (failure as? ApiFailure)?.retryAt)
            }
        }
    }

    private fun updateCreated(next: CreatedLink) {
        val sheet = model.state.sheet as? DocumentSheet.Created ?: return
        if (sheet.created.token == next.token) model.state = model.state.copy(sheet = DocumentSheet.Created(next))
    }

    fun resend(link: DocumentLinkDto) {
        if (!model.desk) return
        model.launchTask { repo ->
            model.state = model.state.copy(error = null, notice = null)
            if (!stillLive(repo, link.id)) return@launchTask
            val result = repo.resend(link.id)
            if (!model.current(repo)) return@launchTask
            model.state = model.state.copy(notice = R.string.documents_code_resent, noticeArg = result.recipientEmailMasked)
            refreshQuietly(repo)
        }
    }

    fun askRevoke(link: DocumentLinkDto) {
        if (!model.desk || model.state.busy) return
        model.state = model.state.copy(sheet = DocumentSheet.Revoke(link), error = null, notice = null)
    }

    fun revoke() {
        val link = (model.state.sheet as? DocumentSheet.Revoke)?.link ?: return
        model.launchTask { repo ->
            model.state = model.state.copy(sheet = null)
            if (!stillLive(repo, link.id)) return@launchTask
            repo.revoke(link.id)
            if (!model.current(repo)) return@launchTask
            model.state = model.state.copy(notice = R.string.documents_link_revoked, noticeArg = null, reconcileLinks = false)
            refreshQuietly(repo)
        }
    }

    /** Reads the current status before acting, so an ended or revoked link is never acted on from a stale screen. */
    private suspend fun stillLive(
        repo: DocumentRepository,
        linkId: String,
    ): Boolean {
        model.fetch(repo, withPhotos = false)
        if (!model.current(repo)) return false
        val fresh =
            model.state.documents
                ?.versions
                .orEmpty()
                .flatMap { it.links }
                .firstOrNull { it.id == linkId }
        val live = fresh != null && DocumentRules.live(fresh, Instant.now())
        if (!live) model.state = model.state.copy(error = R.string.error_document_link_not_active)
        return live
    }

    private companion object {
        const val CHANNEL_SHARE = "share"
        const val CHANNEL_COPY = "copy"
        const val SERVER_ERROR = 500
        const val TIMEOUT = 408
        const val TOO_EARLY = 425
    }
}

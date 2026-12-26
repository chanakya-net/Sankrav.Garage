package com.sankrav.garage.features.documents

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.documents.DocumentRepository
import com.sankrav.garage.core.photos.imageUrl
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import java.time.Instant

/**
 * Refreshes short-lived photo preview SAS URLs without adding or dropping photos behind [DocumentsModel.fetch].
 * Automatic renewal runs only when links are expiring, at most once per URL, so storage outages never loop.
 */
internal class DocumentPhotos(
    private val model: DocumentsModel,
    private val scope: CoroutineScope,
    private val now: () -> Instant = Instant::now,
) {
    private var job: Job? = null
    private var lastRefresh: Instant? = null
    private val attemptedUrls = mutableSetOf<String>()

    fun reset() {
        job?.cancel()
        job = null
        lastRefresh = null
        attemptedUrls.clear()
    }

    /** Cancels an in-flight renewal so a newer fetch cannot be overwritten, clearing its throttle timestamp. */
    fun cancel() {
        val active = job?.isActive == true
        if (active) lastRefresh = null
        job?.cancel()
        job = null
        if (active) markEnded()
    }

    /** A full fetch brought fresh links; clear earlier URL failure marks. */
    fun refreshed() {
        attemptedUrls.clear()
    }

    fun hasExpired(): Boolean {
        val threshold = now().plusSeconds(RENEW_LEAD_SECONDS)
        return model.canCreate && model.state.photos.any { !it.linksExpireAt.isAfter(threshold) }
    }

    /**
     * Renews expired photo links on resume/tab revisit ([failedUrl] null), or in response to an image error for an
     * expired link ([failedUrl] non-null). Returns true only when an automatic renewal is started or already in flight
     * for an expired URL; non-expired failures return false so the tile shows Retry instead of looping.
     */
    fun renew(failedUrl: String? = null): Boolean {
        val repo = model.repository ?: return false
        if (!canRenew()) return false
        val current = now()
        if (failedUrl != null && !canAutoRenew(failedUrl, current)) return false
        if (job?.isActive == true) {
            if (failedUrl != null) attemptedUrls.add(failedUrl)
            return true
        }
        val recent = lastRefresh?.let { !current.isAfter(it.plusSeconds(RENEW_MIN_SECONDS)) } == true
        if (recent) return false
        if (failedUrl != null) attemptedUrls.add(failedUrl)
        startRenewal(repo, current)
        return true
    }

    /** Explicit Retry tap: renews an expired link without checking [attemptedUrls] or the automatic throttle. */
    fun retry(failedUrl: String): Boolean {
        val repo = model.repository ?: return false
        if (!canRenew()) return false
        val current = now()
        if (!isExpiredUrl(failedUrl, current)) return false
        attemptedUrls.add(failedUrl)
        if (job?.isActive == true) return true
        startRenewal(repo, current)
        return true
    }

    private fun canRenew(): Boolean = model.canCreate && !model.state.busy && !coolingDown(model.state.retryAt)

    private fun isExpiredUrl(
        failedUrl: String,
        current: Instant,
    ): Boolean {
        val photo = model.state.photos.firstOrNull { imageUrl(it.previewUrl) == failedUrl } ?: return false
        return !photo.linksExpireAt.isAfter(current.plusSeconds(RENEW_LEAD_SECONDS))
    }

    private fun canAutoRenew(
        failedUrl: String,
        current: Instant,
    ): Boolean = isExpiredUrl(failedUrl, current) && failedUrl !in attemptedUrls

    private fun startRenewal(
        repo: DocumentRepository,
        current: Instant,
    ) {
        lastRefresh = current
        job = scope.launch { refreshUrls(repo) }
    }

    private suspend fun refreshUrls(repo: DocumentRepository) {
        val fresh =
            try {
                repo.savedPhotos()
            } catch (failure: GarageFailure) {
                handleFailure(repo, failure)
                if (model.current(repo)) markEnded()
                return
            }
        if (!model.current(repo)) return
        val byId = fresh.associateBy { it.id }
        val updated = model.state.photos.map { existing -> byId[existing.id] ?: existing }
        model.state = model.state.copy(photos = updated, photoRenewalEnded = model.state.photoRenewalEnded + 1)
    }

    private fun markEnded() {
        model.state = model.state.copy(photoRenewalEnded = model.state.photoRenewalEnded + 1)
    }

    private fun handleFailure(
        repo: DocumentRepository,
        failure: GarageFailure,
    ) {
        if (!model.current(repo) || model.lost(failure)) return
        val retryAt = (failure as? ApiFailure)?.retryAt
        if (retryAt != null) model.cool(repo, retryAt)
    }

    internal companion object {
        const val RENEW_LEAD_SECONDS = 30L
        const val RENEW_MIN_SECONDS = 10L
    }
}

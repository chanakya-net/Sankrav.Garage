package com.sankrav.garage.features.photos

import android.os.SystemClock
import androidx.annotation.StringRes
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.GarageServices
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.damage.DamageOval
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.outbox.accessLost
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.PhotoRepository
import com.sankrav.garage.core.photos.renewalMillis
import com.sankrav.garage.core.text.ErrorText
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import java.time.Instant

/** Every callback holds a job-specific instance. A switch cancels it instead of retargeting a pending camera result. */
internal class PhotosModel(
    private val services: GarageServices,
    saved: SavedStateHandle,
    private val session: () -> SessionState = { services.session.state.value },
) : ViewModel() {
    val picker = GalleryPicker(saved, session)
    val pendingPickerJob: String? get() = picker.pendingJob
    private var routing = false
    var promptedForPhotos = false
    var requestedLocation = false

    /**
     * Claims a cold-start picker result and lets [open] select its job. The feature reset that selecting a job
     * performs keeps the claimed result, so the job's Photos task can still apply it once the job read succeeds.
     */
    fun restorePickerJob(
        workspace: Workspace,
        open: (String) -> Unit,
    ): String? {
        val target = picker.claim(workspace) ?: return null
        routing = true
        try {
            open(target)
        } finally {
            routing = false
        }
        return target
    }

    var task by mutableStateOf<PhotoTask?>(null)
        private set

    fun bind(
        workspace: Workspace,
        id: String,
        locked: Boolean = false,
    ) {
        val previous = task?.takeIf { it.matches(workspace, id) }
        if (previous?.locked == locked) return
        close(keepPicker = picker.claimed(id) || (task == null && picker.restoring))
        val parent = viewModelScope.coroutineContext
        val scope = CoroutineScope(parent + SupervisorJob(parent[Job]))
        task = PhotoTask(services, workspace, id, scope, locked, previous).also(picker::applyTo)
    }

    /** A completion boundary invalidates every pending picker, shutter, upload preparation and removal callback. */
    fun observeJob(job: JobDetailDto) {
        val active = task ?: return
        if (active.jobId == job.id && !active.lost) {
            bind(active.workspace, job.id, job.workStatus.workLocked)
        }
    }

    /**
     * A closed job, sign-out or lost access drops picker results at once. Only an unclaimed cold-start result, or a
     * claimed one while its job is being selected, survives for a session that may still apply it.
     */
    fun reset() {
        picker.validate(session())
        close(keepPicker = routing || (task == null && picker.restoring))
    }

    private fun close(keepPicker: Boolean) {
        if (!keepPicker) picker.clear()
        task?.close()
        task = null
    }

    fun reload() {
        task?.load()
    }
}

internal class PhotoTask(
    private val services: GarageServices,
    val workspace: Workspace,
    val jobId: String,
    private val scope: CoroutineScope,
    val locked: Boolean,
    previous: PhotoTask?,
) {
    private val repo = PhotoRepository(services.api, services.session)
    private var read: Job? = null
    private var foreground = false
    private var renewal: Job? = null
    private var brokenUntil = 0L
    var removalMessage by mutableStateOf<Int?>(null)
        private set
    val gallery: GallerySelection = GallerySelection().apply { expanded = previous?.gallery?.expanded }
    val processor = services.photos
    val damage = services.damage
    val review = services.damageReview
    val capture = PhotoCapture(services, workspace, jobId, scope, locked)
    val local =
        services.outbox
            .observe(workspace)
            .map { items ->
                items.filter { it.itemType == OutboxType.PHOTO && it.jobId == jobId && it.belongsTo(workspace.scope) }
            }.catch { emit(emptyList()) }
    val canRemove = !locked && workspace.role in setOf(WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser)
    var saved: List<JobPhotoDto> by mutableStateOf(previous?.saved ?: emptyList<JobPhotoDto>())
        private set
    var lost by mutableStateOf(false)
        private set
    var problem by mutableStateOf<Int?>(null)
        private set
    var retryAt by mutableStateOf<Instant?>(null)
        private set
    var viewing: String? by mutableStateOf(previous?.viewing)
    var discarding by mutableStateOf<OutboxItem?>(null)
    var removalId by mutableStateOf<String?>(null)
    var details: Boolean by mutableStateOf(previous?.details == true)
    var loading by mutableStateOf(false)
        private set
    var deleting by mutableStateOf(false)
        private set

    fun matches(
        ws: Workspace,
        id: String,
    ) = ws.epoch == workspace.epoch && id == jobId

    fun close() {
        capture.done()
        scope.cancel()
    }

    fun full(item: OutboxItem) = services.outbox.full(item)

    fun preview(item: OutboxItem) = services.outbox.preview(item)

    fun closeViewer() {
        viewing = null
        details = false
        removalId = null
    }

    fun dismissRemoval() {
        removalMessage = null
    }

    fun retryRead() {
        dismissRemoval()
        load()
    }

    fun start() {
        dismissRemoval()
        foreground = true
        load()
    }

    fun stop() {
        foreground = false
        renewal?.cancel()
        if (!lost) read?.cancel()
    }

    fun load() {
        if (jobId.startsWith("intake:") || !foreground || lost || deleting) return
        renewal?.cancel()
        read?.cancel()
        read =
            scope.launch {
                waitFor(retryAt)
                loading = true
                try {
                    val page = repo.page(workspace, jobId)
                    saved = page.photos
                    scheduleRenewal(page.date)
                    if (saved.none { it.id == removalId }) removalId = null
                    if (viewing != null && saved.none { it.id == viewing }) {
                        closeViewer()
                    }
                    problem = null
                } catch (failure: GarageFailure) {
                    report(failure)
                } finally {
                    loading = false
                }
            }
    }

    private fun scheduleRenewal(serverDate: Instant?) {
        val expiry = saved.minOfOrNull { it.linksExpireAt } ?: return
        renewal =
            scope.launch {
                delay(renewalMillis(expiry, serverDate, Instant.now()))
                load()
            }
    }

    fun broken() {
        val now = SystemClock.elapsedRealtime()
        if (!foreground || loading || now < brokenUntil) return
        brokenUntil = now + 10_000L
        load()
    }

    private suspend fun report(failure: GarageFailure) {
        val api = failure as? ApiFailure
        retryAt = api?.retryAt ?: retryAt
        problem = ErrorText.forFailure(api?.code, api?.status, failure is NetworkFailure)
        if (api?.accessLost() == true && api.code != "Photo.NotFound") {
            lost = true
            saved = emptyList()
            closeViewer()
            capture.done()
            services.outbox.block(workspace, jobId)
        }
    }

    fun remove(refreshJob: () -> Unit) {
        val id = removalId ?: return
        if (lost || !canRemove || deleting || coolingDown(retryAt)) return
        removalId = null
        deleting = true
        removalMessage = null
        renewal?.cancel()
        read?.cancel()
        scope.launch {
            try {
                repo.remove(workspace, jobId, id)
                saved = saved.filterNot { it.id == id }
                removalMessage = R.string.jobs_history_photo_removed
                closeViewer()
            } catch (failure: GarageFailure) {
                report(failure)
                removalMessage = problem
                problem = null
                closeViewer()
            } finally {
                deleting = false
            }
            if (!lost) {
                refreshJob()
                load()
            }
        }
    }

    fun retry(item: OutboxItem) {
        if (!locked) {
            dismissRemoval()
            changeLocal(item, false)
        }
    }

    /** The answers for one photo. It is sent afterwards, with the confirmed marks drawn in. */
    fun answer(
        item: OutboxItem,
        marks: List<DamageOval>,
    ) {
        review.confirm(item.id, marks)
        scope.launch {
            try {
                services.outbox.answer(workspace, item.id, redraw = marks.isNotEmpty())
            } catch (failure: GarageFailure) {
                report(failure)
            }
        }
    }

    fun discard() {
        val item = discarding ?: return
        discarding = null
        changeLocal(item, true)
    }

    private fun changeLocal(
        item: OutboxItem,
        discard: Boolean,
    ) {
        if (lost || item.jobId != jobId || !item.belongsTo(workspace.scope)) return
        deleting = discard
        scope.launch {
            try {
                if (discard) services.outbox.discard(workspace, item.id) else services.outbox.retry(workspace, item.id)
            } catch (failure: GarageFailure) {
                report(failure)
            } finally {
                deleting = false
            }
        }
    }
}

internal enum class Kind(
    @param:StringRes val label: Int,
) {
    All(R.string.photos_kind_all),
    Outside(R.string.photos_kind_outside),
    Inside(R.string.photos_kind_inside),
    Damage(R.string.photos_kind_damage),
    FuelGauge(R.string.photos_kind_fuel_gauge),
    Other(R.string.photos_kind_other),
}

internal enum class Prompt(
    val kind: Kind,
    @param:StringRes val label: Int,
) {
    FuelGauge(Kind.FuelGauge, R.string.photos_guide_fuel_gauge),
    Front(Kind.Outside, R.string.photos_guide_front),
    Right(Kind.Outside, R.string.photos_guide_right),
    Back(Kind.Outside, R.string.photos_guide_back),
    Left(Kind.Outside, R.string.photos_guide_left),
    Inside(Kind.Inside, R.string.photos_guide_inside),
    Damage(Kind.Damage, R.string.photos_guide_damage),
}

package com.sankrav.garage.features.photos

import android.net.Uri
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.sankrav.garage.GarageServices
import com.sankrav.garage.R
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.photos.Coordinates
import com.sankrav.garage.core.photos.PhotoInput
import com.sankrav.garage.core.photos.TimedFix
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.time.Instant

internal class PhotoCapture(
    private val services: GarageServices,
    private val ws: Workspace,
    private val jobId: String,
    private val scope: CoroutineScope,
    private val locked: Boolean,
) {
    private val disabled get() = locked || !scope.isActive
    private var selected = emptyList<PhotoInput>()
    private var capturedAt = Instant.EPOCH
    private var shotKind = Kind.All
    private var warm: TimedFix? = null
    private var position: Deferred<Coordinates?>? = null
    val selectionCount get() = selected.size

    var filter by mutableStateOf(Kind.All)
    var prompt by mutableStateOf<Prompt?>(null)
        private set
    var camera by mutableStateOf(false)
        private set
    var choosing by mutableStateOf(false)
        private set
    var flash by mutableStateOf(false)
    var busy by mutableStateOf(false)
        private set
    var problem by mutableStateOf<Int?>(null)
        private set
    var pickerOpen by mutableStateOf(false)
        private set
    var permissionAsked by mutableStateOf(false)

    var guide: List<Prompt> = Prompt.entries
        private set

    fun start(
        guided: Boolean,
        remaining: List<Prompt> = Prompt.entries,
    ) {
        if (disabled || busy || camera || pickerOpen || choosing) return
        problem = null
        guide = remaining.ifEmpty { Prompt.entries }
        prompt = if (guided) guide.first() else null
        camera = true
        permissionAsked = false
    }

    fun done() {
        problem = null
        prompt = null
        camera = false
        flash = false
        pickerOpen = false
        warm = null
        discard()
    }

    fun next() {
        val step = prompt ?: return
        problem = null
        val next = guide.firstOrNull { it.ordinal > step.ordinal }
        if (next == null) done() else prompt = next
    }

    fun discard() {
        choosing = false
        selected = emptyList()
        position?.cancel()
        position = null
    }

    fun beginPicker(): Boolean {
        if (disabled || busy || pickerOpen || choosing) return false
        problem = null
        warm = services.photos.location.snapshot()
        pickerOpen = true
        return true
    }

    fun restore(result: PickerResult) {
        if (!beginPicker()) return
        filter = result.request.filter
        guide = result.request.guide
        prompt = result.request.prompt
        camera = prompt != null
        picked(result.uris, result.pickedAt)
    }

    fun pickerUnavailable() {
        picked(emptyList())
        problem = R.string.photos_unreadable
    }

    fun shutter(): Boolean {
        if (disabled || !camera || busy || pickerOpen || choosing) return false
        busy = true
        // CameraX returns asynchronously. A category change after the shutter applies to the next shot.
        shotKind = prompt?.kind ?: filter
        capturedAt = Instant.now()
        position = services.photos.location.capture(scope)
        problem = null
        return true
    }

    fun captured(output: ByteArrayOutputStream?) {
        if (disabled || !busy || !camera) return
        busy = false
        if (output == null) {
            discard()
            problem = R.string.photos_camera_unavailable
        } else {
            accept(listOf(PhotoInput.Camera(output)), shotKind)
        }
    }

    fun picked(
        uris: List<Uri>,
        at: Instant = Instant.now(),
    ) {
        if (disabled || !pickerOpen) return
        pickerOpen = false
        val snapshot = warm
        warm = null
        if (uris.isEmpty() || busy) return
        capturedAt = at
        position = if (Instant.now() <= at.plusSeconds(10)) services.photos.location.capture(scope, snapshot) else null
        accept(uris.map { PhotoInput.Gallery(it) }, prompt?.kind ?: filter)
    }

    private fun accept(
        sources: List<PhotoInput>,
        kind: Kind,
    ) {
        selected = sources
        if (kind == Kind.All) choosing = true else save(kind)
    }

    fun save(kind: Kind) {
        if (disabled || busy || kind == Kind.All || selected.isEmpty()) return
        // A category chosen for an All shot becomes the default for the rest of this camera session.
        if (camera && choosing && filter == Kind.All) filter = kind
        val sources = selected
        val at = capturedAt
        val fix = position
        position = null
        discard()
        busy = true
        problem = null
        scope.launch {
            try {
                for (source in sources) {
                    saveOne(source, kind, at, fix)
                }
                if (camera && problem == null) next()
            } catch (_: GarageFailure) {
                problem = R.string.photos_unreadable
            } finally {
                fix?.cancel()
                busy = false
            }
        }
    }

    private suspend fun saveOne(
        source: PhotoInput,
        kind: Kind,
        at: Instant,
        fix: Deferred<Coordinates?>?,
    ) {
        val queue = services.outbox
        currentCoroutineContext().ensureActive()
        val row = withContext(NonCancellable) { queue.reserve(ws, jobId, kind.name, source is PhotoInput.Gallery, at) }
        try {
            val staged = services.photos.stage(queue.raw(row), source, row, fix)
            if (!queue.prepare(ws, staged)) problem = R.string.photos_unreadable
        } catch (cancelled: CancellationException) {
            withContext(NonCancellable) { queue.abandon(row) }
            throw cancelled
        } catch (failure: Exception) {
            val code = (failure as? ApiFailure)?.code ?: "Photo.InvalidFile"
            withContext(NonCancellable) { queue.abandon(row) }
            problem =
                when (code) {
                    "Photo.InvalidEvidence" -> R.string.error_photo_invalid_evidence
                    "Photo.TooLarge" -> R.string.photos_too_large
                    else -> R.string.photos_unreadable
                }
        }
    }
}

package com.sankrav.garage.features.photos

import android.content.ActivityNotFoundException
import android.net.Uri
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.bucket
import java.time.Instant
import java.util.UUID

/** The registration must exist even before a remembered session or the job pane is restored. */
@Composable
internal fun PhotoPickerHost(
    model: PhotosModel,
    session: SessionState,
) {
    val picker = model.picker
    SideEffect { picker.validate(session) }
    val ticket = picker.ticket ?: return
    val registry = requireNotNull(LocalActivityResultRegistryOwner.current).activityResultRegistry
    DisposableEffect(ticket, registry) {
        val contract = ActivityResultContracts.PickMultipleVisualMedia(60)
        val launcher =
            registry.register("garage-picture-" + ticket.nonce, contract) { uris ->
                picker.received(ticket, uris)
            }
        if (picker.shouldLaunch(ticket)) {
            try {
                launcher.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
            } catch (_: ActivityNotFoundException) {
                picker.unavailable(ticket)
            }
        }
        onDispose { launcher.unregister() }
    }
}

/** Only these routing values are saved. A result URI is never written into application saved state. */
internal data class PickerTicket(
    val nonce: String,
    val membership: String,
    val jobId: String,
    val filter: Kind,
    val prompt: Prompt?,
    val guide: List<Prompt>,
) {
    fun matches(ws: Workspace) = membership == fingerprint(ws)

    fun encode(): String {
        val steps = guide.joinToString(",") { it.name }
        return listOf(nonce, membership, jobId, filter.name, prompt?.name.orEmpty(), steps).joinToString("|")
    }

    companion object {
        private fun fingerprint(ws: Workspace) = ws.scope.bucket() + ":" + ws.role.name

        fun forTask(task: PhotoTask) =
            PickerTicket(
                UUID.randomUUID().toString(),
                fingerprint(task.workspace),
                task.jobId,
                task.capture.filter,
                task.capture.prompt,
                task.capture.guide,
            )

        fun decode(saved: String?): PickerTicket? {
            val parts = saved?.split('|') ?: return null
            if (parts.size !in 5..6) return null
            return runCatching {
                val nonce = UUID.fromString(parts[0]).toString()
                val job = UUID.fromString(parts[2]).toString()
                val prompt = parts[4].takeIf { it.isNotBlank() }?.let(Prompt::valueOf)
                val guide = if (parts.size == 6) parts[5].split(',').map(Prompt::valueOf) else Prompt.entries
                require(prompt == null || prompt in guide)
                PickerTicket(nonce, parts[1], job, Kind.valueOf(parts[3]), prompt, guide)
            }.getOrNull()
        }
    }
}

internal class GalleryPicker(
    private val saved: SavedStateHandle,
    private val session: () -> SessionState,
) {
    var ticket by mutableStateOf(PickerTicket.decode(saved[KEY]))
        private set
    var pendingJob by mutableStateOf<String?>(null)
        private set
    private var launching = false
    private var origin: PhotoTask? = null
    private var returned: PickerResult? = null

    fun open(task: PhotoTask) {
        val ws = (session() as? SessionState.Active)?.workspace ?: return
        if (!task.matches(ws, task.jobId) || task.lost || ticket != null || !task.capture.beginPicker()) return
        task.dismissRemoval()
        val next = PickerTicket.forTask(task)
        origin = task
        launching = true
        saved[KEY] = next.encode()
        ticket = next
    }

    /** A picker still open or a result not yet claimed after process death. Session restoration must keep it. */
    val restoring: Boolean
        get() = origin == null && (pendingJob != null || (ticket != null && returned == null))

    /** A claimed cold-start result waits for the Photos task of [jobId] to apply it. */
    fun claimed(jobId: String): Boolean = origin == null && ticket == null && pendingJob == null && returned?.request?.jobId == jobId

    fun shouldLaunch(request: PickerTicket): Boolean {
        val start = launching && ticket == request
        launching = false
        return start
    }

    fun unavailable(request: PickerTicket) {
        if (ticket != request) return
        origin?.capture?.pickerUnavailable()
        clear()
    }

    fun received(
        request: PickerTicket,
        uris: List<Uri>,
    ) {
        if (ticket != request) return
        val live = origin
        val ws = (session() as? SessionState.Active)?.workspace
        clear()
        if (live != null) {
            if (ws != null && live.matches(ws, request.jobId) && request.matches(ws) && !live.lost) live.capture.picked(uris)
        } else if (uris.isNotEmpty()) {
            returned = PickerResult(request, uris, Instant.now())
            pendingJob = request.jobId
            validate(session())
        }
    }

    fun validate(state: SessionState) {
        val request = ticket ?: returned?.request ?: return
        val keep =
            when (state) {
                SessionState.Restoring -> {
                    origin == null
                }

                is SessionState.Locked -> {
                    origin == null && state.reason == LockReason.Unavailable
                }

                is SessionState.Active -> {
                    request.matches(state.workspace) &&
                        (origin?.workspace?.epoch ?: state.workspace.epoch) == state.workspace.epoch
                }

                else -> {
                    false
                }
            }
        if (!keep) clear()
    }

    fun claim(workspace: Workspace): String? {
        val restored = returned ?: return null
        if (pendingJob == null) return null
        val active = (session() as? SessionState.Active)?.workspace ?: return null
        if (active != workspace || !restored.request.matches(workspace)) {
            clear()
            return null
        }
        pendingJob = null
        return restored.request.jobId
    }

    /** Called only after the normal job read authorizes the restored member, including assignment and status. */
    fun applyTo(task: PhotoTask) {
        val result = returned ?: return
        if (pendingJob != null) return
        clear()
        val request = result.request
        if ((session() as? SessionState.Active)?.workspace != task.workspace) return
        if (task.locked || task.lost || task.jobId != request.jobId || !request.matches(task.workspace)) return
        task.capture.restore(result)
    }

    fun clear() {
        origin = null
        launching = false
        returned = null
        pendingJob = null
        ticket = null
        saved.remove<String>(KEY)
    }

    private companion object {
        const val KEY = "photo-picker-target"
    }
}

internal class PickerResult(
    val request: PickerTicket,
    val uris: List<Uri>,
    val pickedAt: Instant,
)

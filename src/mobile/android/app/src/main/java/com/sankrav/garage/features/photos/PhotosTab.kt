package com.sankrav.garage.features.photos

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.Scale
import java.time.Instant

@Composable
internal fun PhotosTab(
    model: PhotosModel,
    workspace: Workspace,
    job: JobDetailDto,
    refreshJob: () -> Unit,
) {
    val locked = job.workStatus.workLocked
    LaunchedEffect(workspace.epoch, job.id, locked) { model.bind(workspace, job.id, locked) }
    val task = model.task?.takeIf { it.matches(workspace, job.id) && !it.lost && it.locked == locked } ?: return
    key(task) {
        val capture = task.capture
        val pick = { model.picker.open(task) }
        val location: @Composable () -> Unit = if (locked) ({}) else locationControls(task)
        LifecycleStartEffect(task) {
            task.start()
            onStopOrDispose { task.stop() }
        }
        val local by task.local.collectAsStateWithLifecycle(emptyList())
        Gallery(task, local, pick, location, job.timeZone)
        if (!locked && capture.camera) PhotoCamera(capture, pick, location)
        if (!locked && capture.choosing) KindSheet(capture)
        task.discarding?.let { DiscardConfirmation(task) }
        val photo = task.saved.firstOrNull { it.id == task.viewing }
        if (photo != null) PhotoViewer(task, photo, job.timeZone, refreshJob)
    }
}

/** Local only. Never load a job or sign a photo URL for a draft target. */
@Composable
internal fun IntakePhotos(
    model: PhotosModel,
    workspace: Workspace,
    target: String,
    next: () -> Unit,
) {
    LaunchedEffect(workspace.epoch, target) { model.bind(workspace, target) }
    val task = model.task?.takeIf { it.matches(workspace, target) } ?: return
    key(task) {
        val capture = task.capture
        val pick = { model.picker.open(task) }
        val location = locationControls(task)
        val local by task.local.collectAsStateWithLifecycle(emptyList())
        Column(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f)) { Gallery(task, local, pick, location, workspace.workshop.timeZone ?: "UTC") }
            PrimaryButton(
                text = stringResource(R.string.intake_next),
                onClick = next,
                enabled = !capture.busy && !capture.pickerOpen && !capture.choosing && !task.deleting,
                modifier = Modifier.fillMaxWidth().padding(Scale.gap).testTag("photos-next"),
            )
        }
        if (capture.camera) PhotoCamera(capture, pick, location)
        if (capture.choosing) KindSheet(capture)
        task.discarding?.let { DiscardConfirmation(task) }
    }
}

@Composable
private fun locationControls(task: PhotoTask): @Composable () -> Unit {
    val context = LocalContext.current
    var allowed by remember(context) {
        mutableStateOf(context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED)
    }
    val request =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            allowed = it[Manifest.permission.ACCESS_COARSE_LOCATION] == true
        }
    val location = task.processor.location
    var enabled by remember(location) { mutableStateOf(location.enabled()) }
    LifecycleStartEffect(location, allowed) {
        enabled = location.enabled()
        val granted = context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED
        if (allowed != granted) {
            allowed = granted
        } else if (granted) {
            location.start()
        }
        onStopOrDispose { location.stop() }
    }
    LifecycleResumeEffect(location, allowed) {
        // Quick Settings can switch location services on while the pane stays started. Refresh the explanation and
        // register again so the listener covers providers that only now exist.
        val on = location.enabled()
        if (on && !enabled && allowed) location.start()
        enabled = on
        onPauseOrDispose { }
    }
    return {
        val explanation =
            when {
                !allowed -> R.string.photos_location_off_session
                !enabled -> R.string.photos_location_services_off
                else -> R.string.photos_location_why
            }
        Text(stringResource(explanation), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (!allowed) {
            Action(R.string.photos_enable_location, Style.Link) {
                request.launch(arrayOf(Manifest.permission.ACCESS_COARSE_LOCATION, Manifest.permission.ACCESS_FINE_LOCATION))
            }
        }
    }
}

/** Blocked outbox items belong only to All. A failed upload stays actionable even when the server has a copy. */
internal class GalleryContent(
    saved: List<JobPhotoDto>,
    local: List<OutboxItem>,
    filter: Kind,
) {
    private val pending = local.filter { row -> saved.none { it.id == row.id } || row.state == OutboxState.FAILED }
    val kinds = saved.map { it.kind } + pending.map { row -> row.photoKind.takeUnless { row.state == OutboxState.BLOCKED } }
    val showFilter = kinds.isNotEmpty() || filter != Kind.All
    val visible = saved.filter { filter == Kind.All || filter.name == it.kind }
    val queued = pending.filter { filter == Kind.All || (it.state != OutboxState.BLOCKED && filter.name == it.photoKind) }
}

@Composable
internal fun Gallery(
    task: PhotoTask,
    local: List<OutboxItem>,
    pick: () -> Unit,
    location: @Composable () -> Unit,
    zone: String,
) {
    val capture = task.capture
    val filter = capture.filter
    val content = GalleryContent(task.saved, local, filter)
    val empty = content.queued.isEmpty() && content.visible.isEmpty() && !task.loading && task.problem == null
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val wide = maxWidth >= Scale.mediumBreakpoint
        val columns = if (maxWidth < Scale.listPaneMin || LocalDensity.current.fontScale > 1.4f) 2 else 3
        val compact = maxHeight < Scale.short
        Column(Modifier.fillMaxSize()) {
            LazyVerticalGrid(
                columns = GridCells.Fixed(columns),
                modifier = Modifier.weight(1f).fillMaxWidth(),
                contentPadding = PaddingValues(horizontal = if (wide) Scale.section else Scale.gap, vertical = Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
                horizontalArrangement = Arrangement.spacedBy(if (wide) Scale.gap else Scale.sm),
            ) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    Column {
                        GalleryStatus(task)
                        if (content.showFilter) GalleryFilter(capture, content.kinds)
                    }
                }
                if (empty) item(span = { GridItemSpan(maxLineSpan) }) { EmptyGallery(filter, compact, task.locked) }
                items(content.queued, key = { "local-" + it.id }) { item -> PendingTile(task, item, zone) }
                items(content.visible, key = { it.id }) { photo -> SavedTile(task, photo, wide) }
                if (!task.locked && compact) {
                    item(span = { GridItemSpan(maxLineSpan) }) { CaptureOptions(task, pick, location) }
                }
            }
            if (!task.locked && !compact) CaptureOptions(task, pick, location)
        }
    }
}

@Composable
private fun EmptyGallery(
    filter: Kind,
    compact: Boolean,
    locked: Boolean,
) {
    Column(
        Modifier.fillMaxWidth().padding(vertical = if (compact) Scale.gap else Scale.hero),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Icon(
            painterResource(R.drawable.ic_photo_camera),
            null,
            Modifier.size(Scale.control),
            tint = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        val label =
            if (filter == Kind.All) {
                stringResource(R.string.photos_empty)
            } else {
                stringResource(R.string.photos_category_empty, stringResource(filter.label))
            }
        Text(label, style = MaterialTheme.typography.titleMedium)
        if (!locked && filter == Kind.All) {
            Text(
                stringResource(R.string.photos_category_later),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun GalleryStatus(task: PhotoTask) {
    val capture = task.capture
    if (task.loading || capture.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
    task.removalMessage?.let {
        val scheme = MaterialTheme.colorScheme
        Text(stringResource(it), color = if (it == R.string.jobs_history_photo_removed) scheme.primary else scheme.error)
    }
    capture.problem?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.error) }
    task.problem?.let {
        Text(stringResource(it), color = MaterialTheme.colorScheme.error)
        val ready = !retryCountdown(task.retryAt)
        Action(R.string.photos_retry, Style.Link, ready, onClick = task::retryRead)
    }
}

@Composable
private fun SavedTile(
    task: PhotoTask,
    photo: JobPhotoDto,
    wide: Boolean,
) {
    val kind = kindLabel(photo.kind)
    Column(Modifier.clickable { task.viewing = photo.id }) {
        var failed by remember(photo.previewUrl) { mutableStateOf(false) }
        val frame = Modifier.fillMaxWidth().aspectRatio(if (wide) 1.5f else 1f).clip(Scale.tile)
        if (failed) {
            Box(frame, contentAlignment = Alignment.Center) {
                Action(R.string.photos_retry, Style.Secondary, !task.loading && !retryCountdown(task.retryAt)) {
                    failed = false
                    task.retryRead()
                }
            }
        } else {
            AsyncImage(
                model = imageUrl(photo.previewUrl),
                imageLoader = task.processor.images,
                contentDescription = kind,
                contentScale = ContentScale.Crop,
                modifier = frame,
                onError = {
                    failed = true
                    task.broken()
                },
            )
        }
        Column(Modifier.padding(vertical = Scale.xs)) {
            Text(kind, style = MaterialTheme.typography.labelLarge)
            if (photo.locationSource == "None") {
                Text(stringResource(R.string.photos_no_location_short), style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}

@Composable
internal fun kindLabel(name: String?) = stringResource(Kind.entries.firstOrNull { it.name == name }?.label ?: Kind.Other.label)

private fun pendingLabel(item: OutboxItem) =
    when (item.state) {
        OutboxState.PREPARING -> R.string.photos_state_preparing
        OutboxState.WAITING -> R.string.photos_state_waiting
        OutboxState.UPLOADING -> R.string.photos_state_uploading
        OutboxState.FAILED -> R.string.photos_state_failed
        OutboxState.BLOCKED -> R.string.photos_state_blocked
    }

@Composable
private fun PendingTile(
    task: PhotoTask,
    item: OutboxItem,
    zone: String,
) {
    val kind = kindLabel(item.photoKind)
    val blocked = item.state == OutboxState.BLOCKED
    Card {
        if (item.sha256Hex != null && !blocked) {
            AsyncImage(
                model = task.preview(item),
                imageLoader = task.processor.images,
                contentDescription = kind,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxWidth().aspectRatio(1f),
            )
        }
        Column(Modifier.padding(Scale.sm)) {
            val failed = item.state == OutboxState.FAILED || blocked
            if (item.state == OutboxState.PREPARING || item.state == OutboxState.UPLOADING) CircularProgressIndicator()
            if (!blocked) {
                Text(kind, style = MaterialTheme.typography.labelLarge)
                if (item.gallery && item.takenAtSource == "Device") {
                    val value = WorkshopDates.formatInstant(item.takenAtIso, zone, LocalConfiguration.current.locales[0])
                    Text(stringResource(R.string.photos_import_time) + " · " + value, style = MaterialTheme.typography.bodySmall)
                }
            }
            PendingStatus(task, item, failed)
        }
    }
}

@Composable
private fun PendingStatus(
    task: PhotoTask,
    item: OutboxItem,
    failed: Boolean,
) {
    val draft = item.jobId.startsWith("intake:") && item.state == OutboxState.WAITING
    val scheme = MaterialTheme.colorScheme
    val label = if (draft) R.string.intake_staged else pendingLabel(item)
    Text(stringResource(label), color = if (failed) scheme.error else scheme.primary)
    if (draft) Action(R.string.photos_discard, Style.Link) { task.discarding = item }
    if (failed || (item.state == OutboxState.WAITING && item.attemptCount > 0)) PendingActions(task, item)
}

@Composable
private fun PendingActions(
    task: PhotoTask,
    item: OutboxItem,
) {
    if (item.state == OutboxState.FAILED) {
        // Photo.InvalidEvidence covers both an early date and unusable embedded GPS. Keep its neutral message.
        val message = if (item.errorCode == "Photo.TooLarge") R.string.photos_too_large else ErrorText.forCode(item.errorCode)
        Text(stringResource(message), style = MaterialTheme.typography.bodySmall)
    }
    if (!task.locked && item.canRetry) {
        val ready = !retryCountdown(item.serverRetryAtEpochMs?.let(Instant::ofEpochMilli))
        Action(R.string.photos_retry, Style.Secondary, ready) { task.retry(item) }
    }
    Action(R.string.photos_discard, Style.Link) { task.discarding = item }
}

@Composable
private fun DiscardConfirmation(task: PhotoTask) {
    ConfirmDialog(
        ConfirmText(
            stringResource(R.string.photos_discard),
            stringResource(R.string.photos_discard_body),
            stringResource(R.string.photos_discard),
            stringResource(R.string.photos_keep),
        ),
        onConfirm = task::discard,
        onDismiss = { task.discarding = null },
    )
}

@Composable
private fun KindSheet(capture: PhotoCapture) {
    val count = capture.selectionCount
    val title =
        if (count == 1) {
            stringResource(R.string.photos_ask_kind_title)
        } else {
            stringResource(R.string.photos_ask_kind_title_many, count.toString())
        }
    GarageSheet(capture::discard, title = title) {
        Kind.entries.filter { it != Kind.All }.forEach { kind ->
            Action(kind.label, Style.Secondary) { capture.save(kind) }
        }
        Action(R.string.photos_ask_kind_discard, Style.Link, onClick = capture::discard)
    }
}

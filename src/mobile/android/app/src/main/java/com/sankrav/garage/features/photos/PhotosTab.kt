package com.sankrav.garage.features.photos

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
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
import androidx.compose.material3.Surface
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
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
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
        val columns = galleryColumns(maxWidth, LocalDensity.current.fontScale)
        val compact = maxHeight < Scale.short
        val photosLabel = stringResource(R.string.ui_photos)
        Column(Modifier.fillMaxSize()) {
            LazyVerticalGrid(
                columns = GridCells.Fixed(columns),
                modifier = Modifier.weight(1f).fillMaxWidth().semantics { contentDescription = photosLabel },
                contentPadding = PaddingValues(horizontal = if (wide) Scale.section else Scale.gap, vertical = Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.field),
                horizontalArrangement = Arrangement.spacedBy(if (wide) Scale.gap else Scale.field),
            ) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    Column(verticalArrangement = Arrangement.spacedBy(Scale.field)) {
                        GalleryStatus(task)
                        if (!task.locked) GuidedInspectionCard(task, content.kinds)
                        if (content.showFilter) GalleryFilter(capture)
                    }
                }
                if (empty) item(span = { GridItemSpan(maxLineSpan) }) { EmptyGallery(filter, compact, task.locked) }
                items(content.queued, key = { "local-" + it.id }) { item -> PendingTile(task, item, zone) }
                items(content.visible, key = { it.id }) { photo -> SavedTile(task, photo, zone) }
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
        Modifier.fillMaxWidth().padding(vertical = if (compact) Scale.gap else Scale.section),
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
    zone: String,
) {
    val kind = kindLabel(photo.kind)
    val scheme = MaterialTheme.colorScheme
    val stamp = WorkshopDates.formatStamp(photo.takenAt.toString(), zone, LocalConfiguration.current.locales[0])
    val subtitle =
        if (photo.locationSource == "None") {
            stringResource(R.string.ui_count, stamp, stringResource(R.string.photos_no_location_short))
        } else {
            stamp
        }
    Surface(
        onClick = { task.viewing = photo.id },
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column {
            var failed by remember(photo.previewUrl) { mutableStateOf(false) }
            Box(Modifier.fillMaxWidth().aspectRatio(PHOTO_RATIO)) {
                if (failed) {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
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
                        modifier = Modifier.fillMaxSize(),
                        onError = {
                            failed = true
                            task.broken()
                        },
                    )
                }
                if (photo.locationSource != "None" && photo.latitude != null && photo.longitude != null) {
                    val context = LocalContext.current
                    LocationBadge(Modifier.align(Alignment.BottomEnd).padding(Scale.sm)) {
                        if (!openPhotoMap(context, photo, kind)) {
                            android.widget.Toast
                                .makeText(context, R.string.error_generic, android.widget.Toast.LENGTH_SHORT)
                                .show()
                        }
                    }
                }
            }
            Column(
                Modifier.padding(horizontal = Scale.field, vertical = Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.pillPad),
            ) {
                Text(
                    kind,
                    style = MaterialTheme.typography.titleSmall,
                    color = scheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    subtitle,
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

private fun galleryColumns(
    width: androidx.compose.ui.unit.Dp,
    fontScale: Float,
): Int =
    when {
        width < Scale.compact && fontScale > 1.4f -> 1
        width >= Scale.mediumBreakpoint -> 3
        else -> 2
    }

@Composable
private fun LocationBadge(
    modifier: Modifier,
    onClick: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val openMap = stringResource(R.string.photos_details_open_map)
    Surface(
        onClick = onClick,
        modifier = modifier.semantics { contentDescription = openMap },
        shape = Scale.chip,
        color = scheme.inverseSurface,
        contentColor = scheme.inverseOnSurface,
    ) {
        Row(
            Modifier.padding(horizontal = Scale.sm, vertical = Scale.pillPad),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            Icon(painterResource(R.drawable.ic_location), contentDescription = null, modifier = Modifier.size(Scale.swatch))
            Text(stringResource(R.string.photos_details_location), style = MaterialTheme.typography.labelSmall, maxLines = 1)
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
                modifier = Modifier.fillMaxWidth().aspectRatio(PHOTO_RATIO),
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

private const val PHOTO_RATIO = 1.33f

package com.sankrav.garage.features.photos

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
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
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.GarageSheet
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
        if (!locked) LaunchedEffect(task) { task.damage.warm() }
        val pick = { model.picker.open(task) }
        val location: @Composable () -> Unit = if (locked) ({}) else locationControls(task, model)
        LifecycleStartEffect(task) {
            task.start()
            onStopOrDispose { task.stop() }
        }
        val local by task.local.collectAsStateWithLifecycle(emptyList())
        Gallery(task, local, pick, location, job.timeZone)
        if (!locked && capture.camera) PhotoCamera(capture, pick, location)
        if (!locked && capture.choosing) KindSheet(capture)
        DamageQuestions(task, local)
        if (task.removalId != null && task.canRemove) RemovalConfirmation(task, refreshJob)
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
        LaunchedEffect(task) { task.damage.warm() }
        val pick = { model.picker.open(task) }
        val location = locationControls(task, model)
        val local by task.local.collectAsStateWithLifecycle(initialValue = null)
        local?.let { IntakeGallery(task, it, pick, location, next) }
        if (capture.camera) PhotoCamera(capture, pick, location)
        if (capture.choosing) KindSheet(capture)
        DamageQuestions(task, local.orEmpty())
    }
}

@Composable
internal fun Gallery(
    task: PhotoTask,
    local: List<OutboxItem>,
    pick: () -> Unit,
    location: @Composable () -> Unit,
    zone: String,
) {
    PhotoGallery(task, GalleryContent.job(task.saved, local, zone), pick, location, next = null)
}

@Composable
internal fun GalleryStatus(task: PhotoTask) {
    val capture = task.capture
    if (task.loading || capture.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
    DamageProgress(task)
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
internal fun PhotoLocation(
    source: String?,
    latitude: Double?,
    longitude: Double?,
    kind: String,
    modifier: Modifier,
) {
    val open = photoMapAction(source, latitude, longitude, kind) ?: return
    val scheme = MaterialTheme.colorScheme
    Surface(
        onClick = open,
        modifier = modifier.padding(Scale.xs).testTag("photo-map"),
        shape = Scale.pill,
        color = scheme.primary,
        contentColor = scheme.onPrimary,
    ) {
        Icon(
            painterResource(R.drawable.ic_location),
            stringResource(R.string.photos_details_open_map),
            Modifier.padding(Scale.sm).size(Scale.icon),
        )
    }
}

@Composable
internal fun photoMapAction(
    source: String?,
    latitude: Double?,
    longitude: Double?,
    kind: String,
): (() -> Unit)? {
    if (source == null || source == "None" || latitude == null || longitude == null) return null
    if (latitude !in -90.0..90.0 || longitude !in -180.0..180.0) return null
    val context = LocalContext.current
    return {
        if (!openPhotoMap(context, latitude, longitude, kind)) {
            android.widget.Toast
                .makeText(context, R.string.error_generic, android.widget.Toast.LENGTH_SHORT)
                .show()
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
internal fun ImportTime(
    item: OutboxItem,
    zone: String,
) {
    if (item.gallery && item.takenAtSource == "Device") {
        val value = WorkshopDates.formatInstant(item.takenAtIso, zone, LocalConfiguration.current.locales[0])
        Text(stringResource(R.string.photos_import_time) + " · " + value, style = MaterialTheme.typography.bodySmall)
    }
}

@Composable
internal fun PendingTile(
    task: PhotoTask,
    item: OutboxItem,
    zone: String,
) {
    val kind = kindLabel(item.photoKind)
    val blocked = item.state == OutboxState.BLOCKED
    Card {
        if (item.sha256Hex != null && !blocked) {
            Box {
                AsyncImage(
                    model = task.preview(item),
                    imageLoader = task.processor.images,
                    contentDescription = kind,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxWidth().aspectRatio(PHOTO_RATIO),
                )
                PhotoLocation(item.locationSource, item.latitude, item.longitude, kind, Modifier.align(Alignment.BottomEnd))
            }
        }
        Column(Modifier.padding(Scale.sm)) {
            val failed = item.state == OutboxState.FAILED || blocked
            if (item.state == OutboxState.PREPARING || item.state == OutboxState.UPLOADING) CircularProgressIndicator()
            if (!blocked) {
                Text(kind, style = MaterialTheme.typography.labelLarge)
                ImportTime(item, zone)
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
internal fun DiscardConfirmation(task: PhotoTask) {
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

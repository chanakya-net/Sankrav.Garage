package com.sankrav.garage.features.photos

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.IntSize
import androidx.core.net.toUri
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.Scale
import kotlinx.coroutines.launch

@Composable
internal fun PhotoViewer(
    task: PhotoTask,
    photo: JobPhotoDto,
    zone: String,
    refreshJob: () -> Unit,
) {
    val close = task::closeViewer
    PhotoStage(
        close = close,
        media = { androidx.compose.runtime.key(photo.id) { Zoomable(task, photo) } },
        actions = {
            Column(
                Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(Scale.gap),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
            ) {
                BrowsePhotos(task, photo)
                if (photo.phoneClockLooksWrong) {
                    Text(stringResource(R.string.photos_details_clock_wrong), color = MaterialTheme.colorScheme.error)
                }
                Action(R.string.photos_information, Style.Secondary) { task.details = true }
                Action(R.string.photos_guide_done, Style.Link, onClick = close)
                if (task.canRemove) {
                    val enabled = !task.deleting && secondsUntil(task.retryAt) == 0L
                    Action(R.string.photos_details_remove, Style.Link, enabled) { task.removing = true }
                }
            }
        },
    )
    if (task.details) {
        GarageSheet(onDismiss = { task.details = false }, title = stringResource(R.string.photos_information)) {
            Metadata(photo, zone)
        }
    }
    if (task.canRemove && task.removing) {
        ConfirmDialog(
            ConfirmText(
                stringResource(R.string.photos_confirm_remove_title),
                stringResource(R.string.photos_confirm_remove_message),
                stringResource(R.string.photos_confirm_remove),
                stringResource(R.string.photos_keep),
            ),
            onConfirm = { task.remove(refreshJob) },
            onDismiss = { task.removing = false },
        )
    }
}

@Composable
private fun Zoomable(
    task: PhotoTask,
    photo: JobPhotoDto,
) {
    var failed by remember(photo.viewUrl) { mutableStateOf(false) }
    if (failed) {
        Action(R.string.photos_retry, Style.Link) {
            failed = false
            task.retryRead()
        }
    } else {
        AsyncImage(
            model = imageUrl(photo.viewUrl),
            imageLoader = task.processor.images,
            contentDescription = kindLabel(photo.kind),
            modifier = Modifier.fillMaxSize().photoZoom(photo.id),
            onError = {
                failed = true
                task.broken()
            },
        )
    }
}

@Composable
private fun Metadata(
    photo: JobPhotoDto,
    zone: String,
) {
    val locale = LocalConfiguration.current.locales[0]
    val timeSource =
        when (photo.takenAtSource) {
            "File" -> R.string.photos_details_time_source_file
            else -> R.string.photos_details_time_source_device
        }
    val taken = WorkshopDates.formatInstant(photo.takenAt.toString(), zone, locale)
    val uploaded = WorkshopDates.formatInstant(photo.uploadedAt.toString(), zone, locale)
    Text(kindLabel(photo.kind), style = MaterialTheme.typography.titleLarge)
    if (photo.phoneClockLooksWrong) Text(stringResource(R.string.photos_details_clock_wrong), color = MaterialTheme.colorScheme.error)
    Text(stringResource(R.string.photos_details_taken) + " · " + taken + " (" + stringResource(timeSource) + ")")
    Text(stringResource(R.string.photos_details_uploaded) + " · " + uploaded)
    Text(stringResource(R.string.photos_details_taken_by) + " · " + photo.takenByName)
    if (photo.locationSource == "None" || photo.latitude == null || photo.longitude == null) {
        Text(stringResource(R.string.photos_location_off))
    } else {
        PhotoMap(photo)
    }
}

@Composable
private fun PhotoMap(photo: JobPhotoDto) {
    val source =
        if (photo.locationSource == "Device") {
            R.string.photos_details_location_source_device
        } else {
            R.string.photos_details_location_source_file
        }
    val latitude = photo.latitude ?: return
    val longitude = photo.longitude ?: return
    val coordinates = mapCoordinates(latitude, longitude)
    val label = kindLabel(photo.kind)
    val context = LocalContext.current
    var failed by remember { mutableStateOf(false) }
    Text(stringResource(R.string.photos_details_location) + " · " + coordinates + " (" + stringResource(source) + ")")
    photo.locationAccuracyM?.let { Text(stringResource(R.string.photos_details_accuracy, it.toBigDecimal().toPlainString())) }
    Action(R.string.photos_details_open_map, Style.Secondary) {
        failed = !openPhotoMap(context, latitude, longitude, label)
    }
    if (failed) Text(stringResource(R.string.error_generic), color = MaterialTheme.colorScheme.error)
}

internal fun openPhotoMap(
    context: Context,
    latitude: Double,
    longitude: Double,
    label: String,
): Boolean {
    if (latitude !in -90.0..90.0 || longitude !in -180.0..180.0) return false
    val coordinates = mapCoordinates(latitude, longitude)
    val encoded = Uri.encode(label)
    val target = "geo:$coordinates?q=$coordinates($encoded)".toUri()
    return try {
        context.startActivity(Intent(Intent.ACTION_VIEW, target))
        true
    } catch (_: ActivityNotFoundException) {
        false
    } catch (_: SecurityException) {
        false
    }
}

internal fun mapCoordinates(
    latitude: Double,
    longitude: Double,
) = latitude.toBigDecimal().stripTrailingZeros().toPlainString() + "," + longitude.toBigDecimal().stripTrailingZeros().toPlainString()

internal fun clampPan(
    offset: Offset,
    scale: Float,
    bounds: IntSize,
): Offset {
    if (scale <= 1f) return Offset.Zero
    val dx = (scale - 1f) * bounds.width / 2f
    val dy = (scale - 1f) * bounds.height / 2f
    return Offset(offset.x.coerceIn(-dx, dx), offset.y.coerceIn(-dy, dy))
}

@Composable
private fun PreviousPhotoIcon() {
    Icon(
        painterResource(R.drawable.ic_chevron_right),
        stringResource(R.string.back),
        Modifier.graphicsLayer { scaleX = -1f },
    )
}

@Composable
private fun BrowsePhotos(
    task: PhotoTask,
    photo: JobPhotoDto,
) {
    val filter = task.capture.filter
    val list = task.saved.filter { filter == Kind.All || it.kind == filter.name }
    val index = list.indexOfFirst { it.id == photo.id }
    if (index < 0 || list.size < 2) return
    val enabled = !task.deleting && !task.removing && !task.details
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
        IconButton(enabled = enabled && index > 0, onClick = { task.viewing = list[index - 1].id }) {
            PreviousPhotoIcon()
        }
        Text(stringResource(R.string.photos_guide_step, (index + 1).toString(), list.size.toString()))
        IconButton(enabled = enabled && index < list.lastIndex, onClick = { task.viewing = list[index + 1].id }) {
            Icon(painterResource(R.drawable.ic_chevron_right), stringResource(R.string.ui_next))
        }
    }
}

@Composable
private fun Modifier.photoZoom(id: String): Modifier {
    var scale by remember(id) { mutableFloatStateOf(1f) }
    var offset by remember(id) { mutableStateOf(Offset.Zero) }
    var bounds by remember { mutableStateOf(IntSize.Zero) }
    val gestures =
        rememberTransformableState { _, zoom, pan, _ ->
            scale = (scale * zoom).coerceIn(1f, 6f)
            offset = clampPan(offset + pan, scale, bounds)
        }
    return this
        .clipToBounds()
        .onSizeChanged {
            bounds = it
            offset = clampPan(offset, scale, it)
        }.transformable(gestures, canPan = { scale > 1f })
        .graphicsLayer {
            scaleX = scale
            scaleY = scale
            translationX = offset.x
            translationY = offset.y
        }
}

@Composable
internal fun IntakePhotoViewer(
    task: PhotoTask,
    photos: List<OutboxItem>,
    initial: Int,
    close: () -> Unit,
) {
    val pager = rememberPagerState(initialPage = initial) { photos.size }
    val scope = rememberCoroutineScope()
    val index = pager.currentPage.coerceAtMost(photos.lastIndex)
    LaunchedEffect(pager.settledPage) {
        photos.getOrNull(pager.settledPage)?.let { task.gallery.viewing = it.id }
    }
    PhotoStage(
        close = close,
        media = {
            HorizontalPager(
                state = pager,
                key = { photos[it].id },
                modifier = Modifier.fillMaxSize().testTag("intake-viewer"),
            ) { page ->
                IntakeImage(task, photos[page])
            }
        },
        actions = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(Scale.gap)) {
                Text(kindLabel(photos[index].photoKind), style = MaterialTheme.typography.titleMedium)
                Row(
                    Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    IconButton(enabled = index > 0, onClick = { scope.launch { pager.animateScrollToPage(index - 1) } }) {
                        PreviousPhotoIcon()
                    }
                    Text(localizedCount(index + 1L) + "/" + localizedCount(photos.size.toLong()))
                    IconButton(enabled = index < photos.lastIndex, onClick = { scope.launch { pager.animateScrollToPage(index + 1) } }) {
                        Icon(painterResource(R.drawable.ic_chevron_right), stringResource(R.string.ui_next))
                    }
                }
                ViewerActions(task, photos[index], pager.isScrollInProgress, close)
            }
        },
    )
}

@Composable
private fun IntakeImage(
    task: PhotoTask,
    item: OutboxItem,
) {
    val label = kindLabel(item.photoKind)
    var failed by remember(item.id) { mutableStateOf(false) }
    Box(Modifier.fillMaxSize().testTag("intake-image-" + item.id), contentAlignment = Alignment.Center) {
        if (failed) {
            Text(stringResource(R.string.photos_unreadable))
        } else {
            AsyncImage(
                model = if (item.photoFilePath == null) task.preview(item) else task.full(item),
                imageLoader = task.processor.images,
                contentDescription = label,
                modifier = Modifier.fillMaxSize().photoZoom(item.id),
                onError = { failed = true },
            )
        }
    }
}

@Composable
private fun ViewerActions(
    task: PhotoTask,
    item: OutboxItem,
    scrolling: Boolean,
    close: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val open = photoMapAction(item.locationSource, item.latitude, item.longitude, kindLabel(item.photoKind))
    Row(
        Modifier.fillMaxWidth().padding(top = Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.gap),
    ) {
        Button(
            onClick = { task.discarding = item },
            enabled = !scrolling && !task.deleting && !task.lost,
            modifier = Modifier.weight(1f).heightIn(min = Scale.target).testTag("viewer-delete-photo-" + item.id),
            shape = Scale.corner,
            colors = ButtonDefaults.buttonColors(containerColor = scheme.error, contentColor = scheme.onError),
            contentPadding = PaddingValues(Scale.sm),
        ) {
            Icon(painterResource(R.drawable.ic_remove_photo), null, Modifier.size(Scale.icon))
            Text(stringResource(R.string.photos_discard), Modifier.padding(start = Scale.sm))
        }
        Button(
            onClick = { open?.invoke() },
            enabled = open != null && !scrolling && !task.deleting && !task.lost,
            modifier = Modifier.weight(1f).heightIn(min = Scale.target).testTag("viewer-location"),
            shape = Scale.corner,
            contentPadding = PaddingValues(Scale.sm),
        ) {
            Icon(painterResource(R.drawable.ic_location), null, Modifier.size(Scale.icon))
            val label = if (open == null) R.string.photos_no_location_short else R.string.photos_details_open_map
            Text(stringResource(label), Modifier.padding(start = Scale.sm))
        }
    }
    Action(R.string.photos_guide_done, Style.Link, onClick = close)
}

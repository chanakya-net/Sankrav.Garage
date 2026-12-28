package com.sankrav.garage.features.photos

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
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

private fun OutboxItem.readyForIntake(): Boolean =
    state == OutboxState.WAITING && sha256Hex != null && intakeKinds.any { it.name == photoKind }

/** Keep failed and preparing items out of completed counts, but always expose their recovery controls. */
@Composable
internal fun IntakeGallery(
    task: PhotoTask,
    local: List<OutboxItem>,
    pick: () -> Unit,
    location: @Composable () -> Unit,
    next: () -> Unit,
) {
    val capture = task.capture
    val enabled = !capture.busy && !capture.pickerOpen && !capture.choosing && !task.deleting && !LocalBusy.current
    val (ready, pending) = local.partition { it.readyForIntake() }
    var adding by remember { mutableStateOf<Kind?>(null) }
    val density = LocalDensity.current
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val compact = maxHeight < Scale.short || density.fontScale > 1.5f
        val columns =
            when {
                maxWidth < Scale.compact || density.fontScale > 1.4f -> 1
                maxWidth >= Scale.mediumBreakpoint -> 3
                else -> 2
            }
        Column {
            LazyVerticalGrid(
                columns = GridCells.Fixed(columns),
                modifier = Modifier.weight(1f).fillMaxWidth().testTag("intake-photo-grid"),
                contentPadding = PaddingValues(horizontal = Scale.gap, vertical = Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.field),
                horizontalArrangement = Arrangement.spacedBy(Scale.field),
            ) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    Column(verticalArrangement = Arrangement.spacedBy(Scale.field)) {
                        GalleryStatus(task)
                        GuidedInspectionCard(task, ready.map { it.photoKind })
                    }
                }
                items(pending, key = { it.id }) { PendingTile(task, it, task.workspace.workshop.timeZone ?: "UTC") }
                items(intakeKinds, key = { it.name }) { kind ->
                    val photos = ready.filter { it.photoKind == kind.name }
                    CategoryCard(task, kind, photos, enabled) { adding = kind }
                }
                if (compact) {
                    item(span = { GridItemSpan(maxLineSpan) }) { IntakeSources(capture, enabled, pick, location) }
                }
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            if (!compact) IntakeSources(capture, enabled, pick, location)
            Button(
                onClick = next,
                enabled = enabled,
                shape = Scale.corner,
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .padding(Scale.gap)
                        .heightIn(min = Scale.target)
                        .testTag("photos-next"),
            ) {
                Text(stringResource(R.string.intake_next), Modifier.weight(1f), style = MaterialTheme.typography.labelLarge)
                Icon(painterResource(R.drawable.ic_chevron_right), null, Modifier.size(Scale.icon))
            }
        }
    }
    task.discarding?.let { DiscardConfirmation(task) }
    adding?.let { kind ->
        GarageSheet({ adding = null }, title = stringResource(kind.label)) {
            GalleryButton(Modifier.fillMaxWidth(), enabled) {
                adding = null
                capture.filter = kind
                pick()
            }
            CaptureButton(Modifier.fillMaxWidth(), enabled) {
                adding = null
                capture.filter = kind
                capture.start(false)
            }
        }
    }
}

@Composable
private fun IntakeSources(
    capture: PhotoCapture,
    enabled: Boolean,
    pick: () -> Unit,
    location: @Composable () -> Unit,
) {
    var options by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().padding(start = Scale.gap, end = Scale.gap, top = Scale.field),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        GalleryButton(Modifier.weight(1f), enabled) {
            capture.filter = Kind.All
            pick()
        }
        CaptureButton(Modifier.weight(1f), enabled) {
            capture.filter = Kind.All
            capture.start(false)
        }
        LocationButton { options = true }
    }
    if (options) GarageSheet({ options = false }, title = stringResource(R.string.photos_details_location)) { location() }
}

@Composable
private fun CategoryCard(
    task: PhotoTask,
    kind: Kind,
    photos: List<OutboxItem>,
    enabled: Boolean,
    add: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val label = stringResource(kind.label)
    val count = localizedCount(photos.size.toLong())
    Surface(
        onClick = add,
        enabled = enabled,
        modifier = Modifier.fillMaxWidth().testTag("photo-add-" + kind.name),
        shape = Scale.tile,
        color = colors.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, colors.outlineVariant),
        shadowElevation = Scale.strokeStrong,
    ) {
        if (photos.isEmpty()) {
            EmptyCategory(label, kind == Kind.Outside)
        } else {
            val pager = rememberPagerState { photos.size }
            Column {
                HorizontalPager(state = pager, key = { photos[it].id }) { page ->
                    LocalPreview(task, photos[page], label)
                }
                Row(Modifier.padding(Scale.field), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(label, style = MaterialTheme.typography.titleSmall)
                        val position = localizedCount((pager.currentPage + 1).coerceAtMost(photos.size).toLong())
                        val total = if (kind == Kind.Outside) localizedCount(OUTSIDE_TARGET.toLong()) else count
                        val progress =
                            when {
                                photos.size > 1 -> "$position/$count"
                                kind == Kind.Outside -> "$count/$total"
                                else -> stringResource(R.string.photos_single)
                            }
                        Text(progress, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                        photos.getOrNull(pager.currentPage)?.let { ImportTime(it, task.workspace.workshop.timeZone ?: "UTC") }
                    }
                    Icon(painterResource(R.drawable.ic_add), stringResource(R.string.photos_add), Modifier.size(Scale.icon))
                }
            }
        }
    }
}

@Composable
private fun EmptyCategory(
    label: String,
    outside: Boolean,
) {
    val colors = MaterialTheme.colorScheme
    val add = stringResource(R.string.ui_count, label, stringResource(R.string.photos_add))
    Column(Modifier.padding(Scale.sm)) {
        Surface(
            Modifier
                .fillMaxWidth()
                .heightIn(min = Scale.hero)
                .drawBehind {
                    val dash = floatArrayOf(Scale.xs.toPx(), Scale.xs.toPx())
                    val stroke = Stroke(Scale.strokeStrong.toPx(), pathEffect = PathEffect.dashPathEffect(dash))
                    drawRoundRect(colors.outline, cornerRadius = CornerRadius(Scale.sm.toPx()), style = stroke)
                },
            shape = Scale.corner,
            color = colors.surfaceContainerLow,
        ) {
            Column(
                Modifier.padding(Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.sm, Alignment.CenterVertically),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                val icon = if (outside) R.drawable.ic_photo_camera else R.drawable.ic_add
                Icon(painterResource(icon), null, Modifier.size(Scale.iconLg), tint = colors.onSurfaceVariant)
                if (!outside) Text(add, style = MaterialTheme.typography.labelMedium)
            }
        }
        if (outside) {
            Text(add, Modifier.padding(top = Scale.sm), style = MaterialTheme.typography.labelMedium)
            Text(localizedCount(0) + "/" + localizedCount(OUTSIDE_TARGET.toLong()), color = colors.onSurfaceVariant)
        }
    }
}

@Composable
private fun LocalPreview(
    task: PhotoTask,
    item: OutboxItem,
    label: String,
) {
    val success = toneColors(Tone.Success)
    Box(Modifier.fillMaxWidth().aspectRatio(1.5f)) {
        AsyncImage(
            model = task.preview(item),
            imageLoader = task.processor.images,
            contentDescription = label,
            contentScale = ContentScale.Crop,
            modifier = Modifier.fillMaxSize(),
        )
        Surface(
            Modifier.align(Alignment.TopStart).padding(start = Scale.sm, top = Scale.sm, end = Scale.control),
            color = success.container,
            contentColor = success.content,
            shape = Scale.pill,
        ) {
            Text(
                stringResource(R.string.photos_saved_short),
                Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
                style = MaterialTheme.typography.labelSmall,
            )
        }
        Surface(
            onClick = { task.discarding = item },
            modifier = Modifier.align(Alignment.TopEnd).padding(Scale.xs).testTag("delete-photo-" + item.id),
            shape = Scale.pill,
            color = MaterialTheme.colorScheme.surfaceContainerLowest,
        ) {
            Icon(
                painterResource(R.drawable.ic_remove_photo),
                stringResource(R.string.photos_discard),
                Modifier.padding(Scale.sm).size(Scale.icon),
            )
        }
        PhotoLocation(item.locationSource, item.latitude, item.longitude, label, Modifier.align(Alignment.BottomEnd))
    }
}

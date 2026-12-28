package com.sankrav.garage.features.photos

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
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
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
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
    val selection = task.gallery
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
            val footer: (@Composable () -> Unit)? = if (compact) ({ IntakeSources(capture, enabled, pick, location) }) else null
            val minimum = Scale.target * 2 + Scale.gap
            val available = this@BoxWithConstraints.maxWidth - Scale.gap * 2 + Scale.sm
            val across = (available / (minimum + Scale.sm)).toInt().coerceIn(1, 4)
            IntakeGrid(task, local, columns, across, enabled, footer)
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
    GalleryDialogs(selection, task, local, pick, enabled)
}

@Composable
private fun GalleryDialogs(
    selection: GallerySelection,
    task: PhotoTask,
    local: List<OutboxItem>,
    pick: () -> Unit,
    enabled: Boolean,
) {
    val capture = task.capture
    selection.viewing?.let { selected ->
        val photos = local.filter { it.readyForIntake() && it.photoKind == selection.expanded?.name }
        val index = photos.indexOfFirst { it.id == selected }
        if (index >= 0) {
            IntakePhotoViewer(task, photos, index) { selection.viewing = null }
        } else {
            LaunchedEffect(selected) { selection.viewing = null }
        }
    }
    task.discarding?.let { DiscardConfirmation(task) }
    selection.adding?.let { kind ->
        GarageSheet({ selection.adding = null }, title = stringResource(kind.label)) {
            GalleryButton(Modifier.fillMaxWidth(), enabled) {
                selection.adding = null
                capture.filter = kind
                pick()
            }
            CaptureButton(Modifier.fillMaxWidth(), enabled) {
                selection.adding = null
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
    toggle: () -> Unit,
    add: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val label = stringResource(kind.label)
    val count = localizedCount(photos.size.toLong())
    val pager = rememberPagerState { photos.size }
    Surface(
        onClick = if (photos.isEmpty()) add else toggle,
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
                    IconButton(
                        onClick = add,
                        enabled = enabled,
                        modifier = Modifier.testTag("photo-more-" + kind.name),
                    ) {
                        Icon(painterResource(R.drawable.ic_add), stringResource(R.string.photos_add), Modifier.size(Scale.icon))
                    }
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
    Column {
        Box(Modifier.fillMaxWidth().aspectRatio(PREVIEW_RATIO).padding(Scale.sm)) {
            Surface(
                Modifier.fillMaxSize().drawBehind {
                    val dash = floatArrayOf(Scale.xs.toPx(), Scale.xs.toPx())
                    val stroke = Stroke(Scale.strokeStrong.toPx(), pathEffect = PathEffect.dashPathEffect(dash))
                    drawRoundRect(colors.outline, cornerRadius = CornerRadius(Scale.sm.toPx()), style = stroke)
                },
                shape = Scale.corner,
                color = colors.surfaceContainerLow,
            ) {
                Box(contentAlignment = Alignment.Center) {
                    val icon = if (outside) R.drawable.ic_photo_camera else R.drawable.ic_add
                    Icon(painterResource(icon), null, Modifier.size(Scale.iconLg), tint = colors.onSurfaceVariant)
                }
            }
        }
        Column(Modifier.padding(Scale.field).heightIn(min = Scale.target), verticalArrangement = Arrangement.Center) {
            Text(label, style = MaterialTheme.typography.titleSmall)
            val add = stringResource(R.string.photos_add)
            val progress = if (outside) localizedCount(0) + "/" + localizedCount(OUTSIDE_TARGET.toLong()) else add
            Text(progress, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
        }
    }
}

private const val PREVIEW_RATIO = 1.5f

@Composable
private fun LocalPreview(
    task: PhotoTask,
    item: OutboxItem,
    label: String,
) {
    val success = toneColors(Tone.Success)
    Box(Modifier.fillMaxWidth().aspectRatio(PREVIEW_RATIO)) {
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
        LocalPhotoActions(task, item, label, corner = Alignment.BottomEnd)
    }
}

@Composable
private fun BoxScope.LocalPhotoActions(
    task: PhotoTask,
    item: OutboxItem,
    label: String,
    prefix: String = "",
    corner: Alignment = Alignment.BottomStart,
) {
    Surface(
        onClick = { task.discarding = item },
        enabled = !task.deleting && !task.lost,
        modifier = Modifier.align(Alignment.TopEnd).padding(Scale.xs).testTag(prefix + "delete-photo-" + item.id),
        shape = Scale.pill,
        color = MaterialTheme.colorScheme.errorContainer,
        contentColor = MaterialTheme.colorScheme.onErrorContainer,
    ) {
        Icon(
            painterResource(R.drawable.ic_remove_photo),
            stringResource(R.string.photos_discard),
            Modifier.padding(Scale.sm).size(Scale.icon),
        )
    }
    PhotoLocation(item.locationSource, item.latitude, item.longitude, label, Modifier.align(corner))
}

@Composable
private fun ExpandedTitle(
    kind: Kind,
    count: Int,
    close: () -> Unit,
) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        val title = stringResource(kind.label) + " (" + localizedCount(count.toLong()) + ")"
        Text(title, Modifier.weight(1f), style = MaterialTheme.typography.titleSmall)
        IconButton(onClick = close, modifier = Modifier.testTag("close-thumbnails")) {
            Icon(painterResource(R.drawable.ic_close), stringResource(R.string.app_close))
        }
    }
}

@Composable
private fun ThumbnailRow(
    task: PhotoTask,
    items: List<OutboxItem>,
    across: Int,
    view: (OutboxItem) -> Unit,
) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
        items.forEach { item ->
            Surface(
                onClick = { view(item) },
                shape = Scale.corner,
                modifier =
                    Modifier
                        .weight(1f)
                        .aspectRatio(1f)
                        .testTag("thumbnail-" + item.id),
            ) {
                val label = kindLabel(item.photoKind)
                Box(Modifier.fillMaxSize()) {
                    AsyncImage(
                        model = task.preview(item),
                        imageLoader = task.processor.images,
                        contentDescription = label,
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.fillMaxSize(),
                    )
                    LocalPhotoActions(task, item, label, "grid-")
                }
            }
        }
        repeat(across - items.size) { Spacer(Modifier.weight(1f)) }
    }
}

@Composable
private fun ColumnScope.IntakeGrid(
    task: PhotoTask,
    local: List<OutboxItem>,
    columns: Int,
    across: Int,
    enabled: Boolean,
    footer: (@Composable () -> Unit)?,
) {
    val selection = task.gallery
    val grid = rememberLazyGridState()
    val (ready, pending) = local.partition { it.readyForIntake() }
    BackHandler(selection.expanded != null) { selection.expanded = null }
    val open = selection.expanded
    val group = ready.filter { it.photoKind == open?.name }
    LaunchedEffect(open, group.isEmpty()) {
        if (open != null) {
            if (group.isEmpty()) selection.expanded = null else grid.scrollToItem(1 + pending.size + intakeKinds.indexOf(open))
        }
    }
    LazyVerticalGrid(
        state = grid,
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
        intakeKinds.chunked(columns).forEach { row ->
            items(row, key = { it.name }) { kind ->
                val photos = ready.filter { it.photoKind == kind.name }
                val toggle = { selection.expanded = if (open == kind) null else kind }
                CategoryCard(task, kind, photos, enabled, toggle) { selection.adding = kind }
            }
            if (open != null && open in row && group.isNotEmpty()) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    ExpandedTitle(open, group.size) { selection.expanded = null }
                }
                items(group.chunked(across), span = { GridItemSpan(maxLineSpan) }) { batch ->
                    ThumbnailRow(task, batch, across) { selection.viewing = it.id }
                }
            }
        }
        if (footer != null) {
            item(span = { GridItemSpan(maxLineSpan) }) { footer() }
        }
    }
}

internal class GallerySelection {
    var expanded by mutableStateOf<Kind?>(null)
    var adding by mutableStateOf<Kind?>(null)
    var viewing by mutableStateOf<String?>(null)
}

package com.sankrav.garage.features.photos

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.layout.wrapContentHeight
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.PagerState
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
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

/** Keep failed and preparing items out of completed counts, but always expose their recovery controls. */
@Composable
internal fun IntakeGallery(
    task: PhotoTask,
    local: List<OutboxItem>,
    pick: () -> Unit,
    location: @Composable () -> Unit,
    next: () -> Unit,
) {
    val content = GalleryContent.intake(local, task.workspace.workshop.timeZone ?: "UTC")
    PhotoGallery(task, content, pick, location, next)
}

@Composable
internal fun PhotoGallery(
    task: PhotoTask,
    content: GalleryContent,
    pick: () -> Unit,
    location: @Composable () -> Unit,
    next: (() -> Unit)?,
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
            val sources: @Composable () -> Unit = { IntakeSources(task, enabled, pick, location) }
            val footer = if (compact && !task.locked) sources else null
            val minimum = Scale.target * 2 + Scale.gap
            val available = this@BoxWithConstraints.maxWidth - Scale.gap * 2 + Scale.sm
            val across = (available / (minimum + Scale.sm)).toInt().coerceIn(1, 4)
            PhotoGrid(task, content, columns, across, enabled, footer)
            if (!task.locked && !compact) {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                IntakeSources(task, enabled, pick, location)
            }
            if (next != null) NextButton(next, enabled)
        }
    }
    GalleryDialogs(selection, task, content, pick, enabled)
}

@Composable
private fun NextButton(
    next: () -> Unit,
    enabled: Boolean,
) {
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

@Composable
private fun GalleryDialogs(
    selection: GallerySelection,
    task: PhotoTask,
    content: GalleryContent,
    pick: () -> Unit,
    enabled: Boolean,
) {
    val capture = task.capture
    task.viewing?.let { selected ->
        val photos = content.group(selection.expanded)
        val index = photos.indexOfFirst { it.id == selected }
        if (index >= 0) {
            PhotoViewer(task, photos, index, content.zone)
        } else {
            LaunchedEffect(selected) { task.closeViewer() }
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
                task.dismissRemoval()
                capture.start(false)
            }
        }
    }
}

@Composable
private fun IntakeSources(
    task: PhotoTask,
    enabled: Boolean,
    pick: () -> Unit,
    location: @Composable () -> Unit,
) {
    val capture = task.capture
    var options by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().padding(start = Scale.gap, end = Scale.gap, top = Scale.field, bottom = Scale.sm),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        GalleryButton(Modifier.weight(1f), enabled) {
            capture.filter = Kind.All
            pick()
        }
        CaptureButton(Modifier.weight(1f), enabled) {
            capture.filter = Kind.All
            task.dismissRemoval()
            capture.start(false)
        }
        LocationButton { options = true }
    }
    if (options) GarageSheet({ options = false }, title = stringResource(R.string.photos_details_location)) { location() }
}

private class CategoryPage(
    val kind: Kind,
    photos: State<List<GalleryPhoto>>,
    val pager: PagerState,
) {
    val photos by photos
}

@Composable
private fun CategoryRow(
    pages: List<CategoryPage>,
    columns: Int,
    task: PhotoTask,
    enabled: Boolean,
) {
    val heights = remember(pages.map { it.kind }) { mutableStateMapOf<Kind, Int>() }
    val tallest = with(LocalDensity.current) { (heights.values.maxOrNull() ?: 0).toDp() }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.field)) {
        pages.forEach { page ->
            val alignment = if (page.photos.isEmpty()) Alignment.CenterVertically else Alignment.Top
            // Measure the natural content so the row can shrink again after the last photo is removed.
            val natural = Modifier.wrapContentHeight(alignment).onSizeChanged { heights[page.kind] = it.height }
            CategoryCard(
                task,
                page,
                enabled,
                Modifier.weight(1f).heightIn(min = tallest),
                natural,
            )
        }
        repeat(columns - pages.size) { Spacer(Modifier.weight(1f)) }
    }
}

@Composable
private fun CategoryCard(
    task: PhotoTask,
    category: CategoryPage,
    enabled: Boolean,
    modifier: Modifier,
    contentModifier: Modifier,
) {
    val kind = category.kind
    val photos = category.photos
    val pager = category.pager
    val selection = task.gallery
    val add = { selection.adding = kind }
    val toggle = { selection.expanded = if (selection.expanded == kind) null else kind }
    val colors = MaterialTheme.colorScheme
    val label = stringResource(kind.label)
    val complete = photos.size >= if (kind == Kind.Outside) OUTSIDE_TARGET else 1
    val success = toneColors(Tone.Success)
    val count = localizedCount(photos.size.toLong())
    Surface(
        onClick = if (photos.isEmpty()) add else toggle,
        enabled = enabled,
        modifier = modifier.testTag("photo-add-" + kind.name),
        shape = Scale.tile,
        color = if (complete) success.container else colors.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, if (complete) success.accent.copy(alpha = 0.3f) else colors.outlineVariant),
    ) {
        if (photos.isEmpty()) {
            EmptyCategory(label, kind == Kind.Outside, contentModifier)
        } else {
            Column(contentModifier) {
                HorizontalPager(state = pager, key = { category.photos[it].id }) { page ->
                    GalleryPreview(task, category.photos[page], label)
                }
                Row(Modifier.padding(Scale.field), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                            if (complete) {
                                Icon(painterResource(R.drawable.ic_check), null, Modifier.size(Scale.iconSm), tint = success.content)
                            }
                            Text(label, style = MaterialTheme.typography.titleSmall)
                        }
                        val position = localizedCount((pager.currentPage + 1).coerceAtMost(photos.size).toLong())
                        val total = if (kind == Kind.Outside) localizedCount(OUTSIDE_TARGET.toLong()) else count
                        val progress =
                            when {
                                photos.size > 1 -> "$position/$count"
                                kind == Kind.Outside -> "$count/$total"
                                else -> stringResource(R.string.photos_single)
                            }
                        Text(progress, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                        val current = photos.getOrNull(pager.currentPage)
                        if (current is GalleryPhoto.Draft) ImportTime(current.item, task.workspace.workshop.timeZone ?: "UTC")
                    }
                    if (!task.locked) {
                        IconButton(onClick = add, enabled = enabled, modifier = Modifier.testTag("photo-more-" + kind.name)) {
                            Icon(painterResource(R.drawable.ic_add), stringResource(R.string.photos_add), Modifier.size(Scale.icon))
                        }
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
    modifier: Modifier,
) {
    val colors = MaterialTheme.colorScheme
    Column(
        modifier = modifier.fillMaxWidth().heightIn(min = Scale.target * 2).padding(Scale.sm),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(Scale.sm, Alignment.CenterVertically),
    ) {
        Icon(
            painterResource(R.drawable.ic_photo_camera),
            stringResource(R.string.photos_add),
            Modifier.size(Scale.iconLg),
            tint = colors.primary,
        )
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Text(label, Modifier.weight(1f, fill = false), style = MaterialTheme.typography.titleSmall)
            if (outside) {
                val progress = localizedCount(0) + "/" + localizedCount(OUTSIDE_TARGET.toLong())
                Text(progress, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
            }
        }
    }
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
    items: List<GalleryPhoto>,
    across: Int,
    view: (GalleryPhoto) -> Unit,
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
                GalleryPreview(task, item, stringResource(item.kind.label), thumbnail = true)
            }
        }
        repeat(across - items.size) { Spacer(Modifier.weight(1f)) }
    }
}

@Composable
private fun ColumnScope.PhotoGrid(
    task: PhotoTask,
    content: GalleryContent,
    columns: Int,
    across: Int,
    enabled: Boolean,
    footer: (@Composable () -> Unit)?,
) {
    val selection = task.gallery
    val grid = rememberLazyGridState()
    val pending = content.pending
    val categories = if (task.locked) intakeKinds.filter { it.name in content.kinds } else intakeKinds
    // A category can move between rows when the screen folds or the font scale changes.
    val pages =
        categories.associateWith { kind ->
            val photos = content.group(kind)
            key(task, kind, photos.isEmpty()) {
                // Lazy rows may still hold the previous card when the pager reads a new count.
                // Keep its key and preview callbacks on the same snapshot as the count.
                val current = rememberUpdatedState(photos)
                CategoryPage(kind, current, rememberPagerState { current.value.size })
            }
        }
    BackHandler(selection.expanded != null) { selection.expanded = null }
    val open = selection.expanded
    val group = content.group(open)
    LaunchedEffect(open, group.isEmpty()) {
        if (open != null) {
            if (group.isEmpty()) selection.expanded = null else grid.scrollToItem(1 + pending.size + categories.indexOf(open) / columns)
        }
    }
    val photosLabel = stringResource(R.string.ui_photos)
    LazyVerticalGrid(
        state = grid,
        columns = GridCells.Fixed(columns),
        modifier =
            Modifier
                .weight(1f)
                .fillMaxWidth()
                .semantics { contentDescription = photosLabel }
                .testTag("intake-photo-grid"),
        contentPadding = PaddingValues(horizontal = Scale.gap, vertical = Scale.field),
        verticalArrangement = Arrangement.spacedBy(Scale.field),
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }) {
            GalleryHeader(task, content)
        }
        items(pending, key = { "local-" + it.id }) { PendingTile(task, it, content.zone) }
        categories.chunked(columns).forEach { row ->
            item(key = "categories-${row.first()}", span = { GridItemSpan(maxLineSpan) }) {
                CategoryRow(row.map { pages.getValue(it) }, columns, task, enabled)
            }
            if (open != null && open in row && group.isNotEmpty()) {
                item(span = { GridItemSpan(maxLineSpan) }) {
                    ExpandedTitle(open, group.size) { selection.expanded = null }
                }
                items(group.chunked(across), span = { GridItemSpan(maxLineSpan) }) { batch ->
                    ThumbnailRow(task, batch, across) { task.viewing = it.id }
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
}

@Composable
private fun GalleryHeader(
    task: PhotoTask,
    content: GalleryContent,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Scale.field)) {
        GalleryStatus(task)
        if (!task.locked) GuidedInspectionCard(task, content.guideKinds)
        if (task.locked && content.ready.isEmpty() && content.pending.isEmpty() && !task.loading && task.problem == null) {
            Text(stringResource(R.string.photos_empty), style = MaterialTheme.typography.bodyMedium)
        }
    }
}

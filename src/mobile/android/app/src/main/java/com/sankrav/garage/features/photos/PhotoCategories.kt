package com.sankrav.garage.features.photos

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.Button
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Scale

/** The same selection filters the gallery and sets the destination for free capture and import. */
@Composable
internal fun CategoryChoices(capture: PhotoCapture) {
    val colors = MaterialTheme.colorScheme
    Text(stringResource(R.string.photos_choose_category), style = MaterialTheme.typography.titleMedium)
    FlowRow(
        modifier = Modifier.fillMaxWidth().testTag("photo-categories"),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Kind.entries.forEach { kind ->
            val selected = capture.filter == kind
            val label = stringResource(kind.label)
            FilterChip(
                selected = selected,
                onClick = { capture.filter = kind },
                modifier = Modifier.testTag("category-" + kind.name),
                enabled = !capture.pickerOpen && !capture.choosing && (capture.camera || !capture.busy),
                label = { Text(label) },
                colors =
                    FilterChipDefaults.filterChipColors(
                        selectedContainerColor = colors.primary,
                        selectedLabelColor = colors.onPrimary,
                        selectedLeadingIconColor = colors.onPrimary,
                    ),
                leadingIcon =
                    if (selected) {
                        { Icon(painterResource(R.drawable.ic_check), null, Modifier.size(Scale.iconSm)) }
                    } else {
                        null
                    },
            )
        }
    }
}

@Composable
internal fun GalleryFilter(
    capture: PhotoCapture,
    kinds: List<String?>,
) {
    var open by remember { mutableStateOf(false) }
    val label = if (capture.filter == Kind.All) R.string.ui_categories else capture.filter.label
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
        Text(
            stringResource(R.string.ui_count, stringResource(R.string.ui_photos), localizedCount(kinds.size.toLong())),
            style = MaterialTheme.typography.titleSmall,
            modifier = Modifier.weight(1f),
        )
        TextButton(
            onClick = { open = true },
            modifier = Modifier.testTag("photo-filter"),
            enabled = !capture.busy && !capture.pickerOpen && !capture.choosing,
        ) {
            Text(stringResource(label))
            Icon(painterResource(R.drawable.ic_expand_more), null)
        }
    }
    if (open) {
        GarageSheet(onDismiss = { open = false }, title = stringResource(R.string.photos_choose_category)) {
            Kind.entries.forEach { kind ->
                val count = kinds.count { kind == Kind.All || kind.name == it }
                TextButton(
                    onClick = {
                        capture.filter = kind
                        open = false
                    },
                    modifier = Modifier.fillMaxWidth().testTag("category-" + kind.name),
                ) {
                    Text(
                        stringResource(R.string.ui_count, stringResource(kind.label), localizedCount(count.toLong())),
                        Modifier.weight(1f),
                    )
                    if (capture.filter == kind) Icon(painterResource(R.drawable.ic_check), null)
                }
            }
        }
    }
}

@Composable
internal fun CaptureOptions(
    task: PhotoTask,
    pick: () -> Unit,
    location: @Composable () -> Unit,
) {
    val capture = task.capture
    val enabled = !capture.busy && !capture.pickerOpen && !LocalBusy.current
    var options by remember { mutableStateOf(false) }
    val camera = {
        task.dismissRemoval()
        capture.start(false)
    }
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        FlowRow(horizontalArrangement = Arrangement.Center) {
            TextButton(enabled = enabled, onClick = {
                task.dismissRemoval()
                capture.start(true)
            }) { Text(stringResource(R.string.photos_guide_start)) }
            TextButton(onClick = { options = true }) { Text(stringResource(R.string.photos_details_location)) }
        }
        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        BoxWithConstraints(Modifier.padding(horizontal = Scale.gap, vertical = Scale.sm).widthIn(max = Scale.form).fillMaxWidth()) {
            if (maxWidth >= Scale.compact && LocalDensity.current.fontScale <= 1.3f) {
                Row(horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    GalleryButton(Modifier.weight(1f), enabled, pick)
                    CaptureButton(Modifier.weight(1.3f), enabled, camera)
                }
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    GalleryButton(Modifier.fillMaxWidth(), enabled, pick)
                    CaptureButton(Modifier.fillMaxWidth(), enabled, camera)
                }
            }
        }
    }
    if (options) GarageSheet(onDismiss = { options = false }, title = stringResource(R.string.photos_details_location)) { location() }
}

@Composable
private fun CaptureButton(
    modifier: Modifier,
    enabled: Boolean,
    take: () -> Unit,
) {
    Button(
        onClick = take,
        modifier = modifier.heightIn(min = Scale.control).testTag("photo-camera"),
        enabled = enabled,
        contentPadding = PaddingValues(Scale.sm),
        shape = Scale.tile,
    ) {
        Icon(painterResource(R.drawable.ic_photo_camera), null, Modifier.size(Scale.icon))
        Text(stringResource(R.string.photos_take), Modifier.padding(start = Scale.sm))
    }
}

@Composable
private fun GalleryButton(
    modifier: Modifier,
    enabled: Boolean,
    pick: () -> Unit,
) {
    FilledTonalButton(
        onClick = pick,
        modifier = modifier.heightIn(min = Scale.control).testTag("photo-picker"),
        enabled = enabled,
        contentPadding = PaddingValues(Scale.sm),
        shape = Scale.tile,
    ) {
        Icon(painterResource(R.drawable.ic_photo_gallery), null, Modifier.size(Scale.icon))
        Text(stringResource(R.string.ui_gallery), Modifier.padding(start = Scale.sm))
    }
}

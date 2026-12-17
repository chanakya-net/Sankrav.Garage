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
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Scale

/** The same selection filters the gallery and sets the destination for free capture and import. */
@Composable
internal fun CategoryChoices(
    capture: PhotoCapture,
    kinds: List<String?>? = null,
    locked: Boolean = false,
) {
    val colors = MaterialTheme.colorScheme
    if (!locked) Text(stringResource(R.string.photos_choose_category), style = MaterialTheme.typography.titleMedium)
    FlowRow(
        modifier = Modifier.fillMaxWidth().testTag("photo-categories"),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Kind.entries.forEach { kind ->
            val selected = capture.filter == kind
            val label = stringResource(kind.label)
            val count = kinds?.count { kind == Kind.All || kind.name == it }
            FilterChip(
                selected = selected,
                onClick = { capture.filter = kind },
                modifier = Modifier.testTag("category-" + kind.name),
                enabled = !capture.pickerOpen && !capture.choosing && (capture.camera || !capture.busy),
                label = { Text(if (count == null) label else label + " · " + localizedCount(count.toLong())) },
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
internal fun CaptureOptions(
    task: PhotoTask,
    pick: () -> Unit,
    location: @Composable () -> Unit,
) {
    val capture = task.capture
    val enabled = !capture.busy && !capture.pickerOpen && !LocalBusy.current
    val camera = {
        task.dismissRemoval()
        capture.start(false)
    }
    Column(Modifier.fillMaxWidth().padding(top = Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
        if (capture.filter == Kind.All) {
            Text(stringResource(R.string.photos_category_later), style = MaterialTheme.typography.bodyMedium)
        }
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            if (maxWidth >= Scale.compact && LocalDensity.current.fontScale <= 1.15f) {
                Row(horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    CaptureButton(Modifier.weight(1f), enabled, camera)
                    GalleryButton(Modifier.weight(1f), enabled, pick)
                }
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    CaptureButton(Modifier.fillMaxWidth(), enabled, camera)
                    GalleryButton(Modifier.fillMaxWidth(), enabled, pick)
                }
            }
        }
        Action(R.string.photos_guide_start, Style.Link, enabled) {
            task.dismissRemoval()
            capture.start(true)
        }
        location()
    }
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
        shape = Scale.corner,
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
    OutlinedButton(
        onClick = pick,
        modifier = modifier.heightIn(min = Scale.control).testTag("photo-picker"),
        enabled = enabled,
        contentPadding = PaddingValues(Scale.sm),
        shape = Scale.corner,
    ) {
        Icon(painterResource(R.drawable.ic_photo_gallery), null, Modifier.size(Scale.icon))
        Text(stringResource(R.string.photos_gallery), Modifier.padding(start = Scale.sm))
    }
}

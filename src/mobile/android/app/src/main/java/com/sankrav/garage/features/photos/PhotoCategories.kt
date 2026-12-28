package com.sankrav.garage.features.photos

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Button
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

internal val intakeKinds = listOf(Kind.FuelGauge, Kind.Outside, Kind.Inside, Kind.Damage, Kind.Other)
private val FILTER_ORDER = listOf(Kind.All) + intakeKinds

/** Choose the destination for free capture and import. */
@Composable
internal fun CategoryChoices(capture: PhotoCapture) {
    val colors = MaterialTheme.colorScheme
    Text(stringResource(R.string.photos_choose_category), style = MaterialTheme.typography.titleMedium)
    FlowRow(
        modifier = Modifier.fillMaxWidth().testTag("photo-categories"),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        FILTER_ORDER.forEach { kind ->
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

/** Each photo satisfies at most one prompt, including the four outside views. */
private fun remainingPrompts(kinds: List<String?>): List<Prompt> {
    val available = kinds.toMutableList()
    return Prompt.entries.filterNot { available.remove(it.kind.name) }
}

@Composable
internal fun GuidedInspectionCard(
    task: PhotoTask,
    kinds: List<String?>,
) {
    val capture = task.capture
    val enabled = !capture.busy && !capture.pickerOpen && !LocalBusy.current
    val scheme = MaterialTheme.colorScheme
    val fuelDone = kinds.any { it == Kind.FuelGauge.name }
    val outsideCount = kinds.count { it == Kind.Outside.name }.coerceAtMost(OUTSIDE_TARGET)
    val damageDone = kinds.any { it == Kind.Damage.name }
    val remaining = remainingPrompts(kinds)
    val totalDone = Prompt.entries.size - remaining.size
    Surface(
        onClick = {
            task.dismissRemoval()
            capture.start(true, remaining)
        },
        enabled = enabled,
        modifier = Modifier.fillMaxWidth().testTag("guided-card"),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth().padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            FlowRow(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Text(stringResource(R.string.photos_guide_start), style = MaterialTheme.typography.titleSmall)
                val progress = localizedCount(totalDone.toLong()) + "/" + localizedCount(Prompt.entries.size.toLong())
                Surface(shape = Scale.pill, color = scheme.surfaceContainerLow) {
                    Text(
                        stringResource(R.string.photos_progress, progress),
                        Modifier.padding(horizontal = Scale.sm, vertical = Scale.pillPad),
                        style = MaterialTheme.typography.labelSmall,
                        color = scheme.onSurfaceVariant,
                    )
                }
            }
            FlowRow(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
            ) {
                GuidedStatusPill(stringResource(R.string.photos_kind_fuel_gauge), fuelDone)
                val outsideProgress = localizedCount(outsideCount.toLong()) + "/" + localizedCount(OUTSIDE_TARGET.toLong())
                GuidedStatusPill(
                    stringResource(R.string.photos_kind_outside) + " ($outsideProgress)",
                    outsideCount >= OUTSIDE_TARGET,
                )
                GuidedStatusPill(stringResource(R.string.photos_kind_inside), Kind.Inside.name in kinds)
                GuidedStatusPill(stringResource(R.string.photos_kind_damage), damageDone)
                GuidedStatusPill(stringResource(R.string.photos_kind_other), Kind.Other.name in kinds)
            }
        }
    }
}

@Composable
private fun GuidedStatusPill(
    label: String,
    done: Boolean,
) {
    val scheme = MaterialTheme.colorScheme
    val success = toneColors(Tone.Success)
    Surface(
        shape = Scale.pill,
        color = if (done) success.container else scheme.surfaceContainerLow,
        contentColor = if (done) success.content else scheme.onSurfaceVariant,
    ) {
        Row(
            Modifier.padding(horizontal = Scale.xs, vertical = Scale.xs),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            if (done) {
                Icon(
                    painterResource(R.drawable.ic_check),
                    contentDescription = null,
                    modifier = Modifier.size(Scale.iconSm),
                    tint = success.accent,
                )
            }
            Text(label, style = MaterialTheme.typography.labelSmall)
        }
    }
}

internal const val OUTSIDE_TARGET = 4

@Composable
internal fun LocationButton(onClick: () -> Unit) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        onClick = onClick,
        modifier = Modifier.size(Scale.control),
        shape = Scale.tile,
        color = scheme.primaryContainer,
        contentColor = scheme.onPrimaryContainer,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Icon(
                painterResource(R.drawable.ic_location),
                contentDescription = stringResource(R.string.photos_details_location),
                modifier = Modifier.size(Scale.icon),
            )
        }
    }
}

@Composable
internal fun CaptureButton(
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
internal fun GalleryButton(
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

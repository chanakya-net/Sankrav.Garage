package com.sankrav.garage.core.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.RadioButton
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.layout.layout
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.PaneMode
import com.sankrav.garage.theme.Scale

/**
 * A modal bottom sheet for pickers and short forms. Content scrolls and stays above the keyboard. On a fold or two-
 * pane window the sheet stays inside the primary region, clear of the hinge; it never grows past [Scale.sheetMaxWidth].
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun GarageSheet(
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
    title: String? = null,
    containerColor: Color = MaterialTheme.colorScheme.surfaceContainerLow,
    content: @Composable ColumnScope.() -> Unit,
) {
    val layout = LocalAdaptiveLayout.current?.takeIf { it.mode != PaneMode.Single }
    val region = layout?.primary
    val insets = WindowInsets.safeDrawing.asPaddingValues()
    val rail = layout?.navigation?.left?.let { maxOf(Scale.none, -it) } ?: Scale.none
    val start = region?.left?.plus(rail)?.plus(insets.calculateLeftPadding(LocalLayoutDirection.current))
    val top = region?.top?.plus(insets.calculateTopPadding())
    val maxWidth: Dp = region?.width?.let { minOf(it, Scale.sheetMaxWidth) } ?: Scale.sheetMaxWidth
    val placed =
        if (region != null && start != null && top != null) {
            // A modal owns a separate window. During a fold its constraints can be narrower than
            // the parent layout. Reserve the sheet width first so an old pane offset cannot consume it.
            modifier.layout { measurable, constraints ->
                val width = minOf(maxWidth.roundToPx(), constraints.maxWidth)
                val left = minOf(start.roundToPx(), constraints.maxWidth - width)
                val height = minOf(region.height.roundToPx(), constraints.maxHeight)
                val above = minOf(top.roundToPx(), constraints.maxHeight - height)
                val child = measurable.measure(constraints.copy(minWidth = 0, maxWidth = width, minHeight = 0, maxHeight = height))
                layout(constraints.maxWidth, above + child.height) { child.placeRelative(left, above) }
            }
        } else {
            modifier
        }
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        modifier = placed,
        sheetState = rememberBottomSheetState(SheetValue.Hidden, setOf(SheetValue.Hidden, SheetValue.Expanded)),
        sheetMaxWidth = maxWidth,
        containerColor = containerColor,
    ) {
        Column(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .imePadding()
                    .verticalScroll(rememberScrollState())
                    .padding(start = Scale.sheetPad, end = Scale.sheetPad, bottom = Scale.sheetBottom),
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            if (title != null) {
                Text(
                    text = title,
                    modifier = Modifier.semantics { heading() },
                    style = MaterialTheme.typography.titleLarge,
                    color = MaterialTheme.colorScheme.onSurface,
                )
            }
            content()
        }
    }
}

/** Text for a confirmation dialog: a question, what happens, and verbs on both buttons. */
internal data class ConfirmText(
    val title: String,
    val body: String,
    val confirm: String,
    val dismiss: String,
)

/**
 * Interrupts only for destructive or irreversible actions (cancel job, remove member, revoke link). The confirm
 * button uses the error colour when [destructive] and gives a haptic confirmation.
 */
@Composable
internal fun ConfirmDialog(
    text: ConfirmText,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
    destructive: Boolean = true,
) {
    val haptics = LocalHapticFeedback.current
    val color = if (destructive) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary
    AlertDialog(
        onDismissRequest = onDismiss,
        modifier = modifier,
        title = { Text(text.title) },
        text = { Text(text.body) },
        confirmButton = {
            TextButton(
                onClick = {
                    haptics.performHapticFeedback(HapticFeedbackType.Confirm)
                    onConfirm()
                },
                colors = ButtonDefaults.textButtonColors(contentColor = color),
            ) { Text(text.confirm) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(text.dismiss) } },
    )
}

/** One choice in a single-choice list. The whole row is the target and reads as a radio button. */
@Composable
internal fun OptionRow(
    text: String,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    supporting: String? = null,
    trailing: (@Composable () -> Unit)? = null,
) {
    Row(
        modifier =
            modifier
                .fillMaxWidth()
                .heightIn(min = Scale.control)
                .selectable(selected, enabled = !LocalBusy.current, role = Role.RadioButton, onClick = onClick)
                .padding(vertical = Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        RadioButton(selected = selected, onClick = null)
        Column(Modifier.weight(1f)) {
            Text(text, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
            if (supporting != null) {
                Text(supporting, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
        trailing?.invoke()
    }
}

/** A sheet listing [options] as radio rows. Choosing one reports it; the caller closes the sheet. */
@Composable
internal fun <T> OptionSheet(
    title: String,
    options: List<T>,
    selected: T?,
    label: (T) -> String,
    onSelect: (T) -> Unit,
    onDismiss: () -> Unit,
) {
    GarageSheet(onDismiss = onDismiss, title = title) {
        Column(Modifier.selectableGroup()) {
            options.forEach { option ->
                OptionRow(text = label(option), selected = option == selected, onClick = { onSelect(option) })
            }
        }
    }
}

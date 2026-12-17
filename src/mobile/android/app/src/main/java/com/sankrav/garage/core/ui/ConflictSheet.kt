package com.sankrav.garage.core.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.withStyle
import com.sankrav.garage.theme.Scale

/** One changed field: its value when editing began, the value the user wants, and the value now on the server. */
internal data class ConflictRow(
    val field: String,
    val original: String,
    val mine: String,
    val theirs: String,
)

/** Labels for [ConflictSheet]. */
internal data class ConflictText(
    val title: String,
    val body: String,
    val original: String,
    val mine: String,
    val theirs: String,
    val keepTheirs: String,
    val applyMine: String,
)

/**
 * Shown on a revision conflict. Each changed field lists original, mine and theirs. Keep theirs accepts the fresh
 * record; Apply mine again re-applies only the fields the user changed on top of it.
 */
@Composable
internal fun ConflictSheet(
    rows: List<ConflictRow>,
    text: ConflictText,
    onKeepTheirs: () -> Unit,
    onApplyMine: () -> Unit,
    onDismiss: () -> Unit,
) {
    GarageSheet(onDismiss = onDismiss, title = text.title) {
        Text(text.body, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        rows.forEachIndexed { index, row ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            Column(Modifier.padding(vertical = Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(row.field, style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onSurface)
                ConflictValue(text.original, row.original, emphasis = false)
                ConflictValue(text.mine, row.mine, emphasis = true)
                ConflictValue(text.theirs, row.theirs, emphasis = true)
            }
        }
        PrimaryButton(text = text.applyMine, onClick = onApplyMine, modifier = Modifier.fillMaxWidth())
        OutlinedButton(
            onClick = onKeepTheirs,
            modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control),
            enabled = !LocalBusy.current,
            shape = Scale.corner,
        ) { Text(text.keepTheirs, style = MaterialTheme.typography.labelLarge) }
    }
}

@Composable
private fun ConflictValue(
    label: String,
    value: String,
    emphasis: Boolean,
) {
    val scheme = MaterialTheme.colorScheme
    val line =
        buildAnnotatedString {
            withStyle(SpanStyle(color = scheme.onSurfaceVariant)) { append(label) }
            append(LABEL_GAP)
            withStyle(SpanStyle(color = if (emphasis) scheme.onSurface else scheme.onSurfaceVariant)) { append(value) }
        }
    Text(line, style = if (emphasis) MaterialTheme.typography.bodyLarge else MaterialTheme.typography.bodyMedium)
}

private const val LABEL_GAP = "  "

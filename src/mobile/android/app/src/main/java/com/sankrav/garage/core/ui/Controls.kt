package com.sankrav.garage.core.ui

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import com.sankrav.garage.theme.Scale

/** True while the shell runs a blocking operation; interactive components disable themselves. */
internal val LocalBusy = compositionLocalOf { false }

/**
 * The one filled action on a screen. While [inProgress] the label stays in place, invisible, so the button keeps its
 * width, and a spinner takes its place. [progressLabel] is announced instead of the label.
 */
@Composable
internal fun PrimaryButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    inProgress: Boolean = false,
    progressLabel: String? = null,
) {
    val scheme = MaterialTheme.colorScheme
    val colors =
        if (inProgress) {
            ButtonDefaults.buttonColors(disabledContainerColor = scheme.primary, disabledContentColor = scheme.onPrimary)
        } else {
            ButtonDefaults.buttonColors()
        }
    Button(
        onClick = onClick,
        modifier =
            modifier
                .heightIn(min = Scale.control)
                .semantics { if (inProgress && progressLabel != null) stateDescription = progressLabel },
        enabled = enabled && !inProgress && !LocalBusy.current,
        shape = Scale.corner,
        colors = colors,
    ) {
        Box(contentAlignment = Alignment.Center) {
            Text(text, Modifier.alpha(if (inProgress) 0f else 1f), style = MaterialTheme.typography.labelLarge)
            if (inProgress) {
                CircularProgressIndicator(
                    modifier = Modifier.size(Scale.icon),
                    color = scheme.onPrimary,
                    strokeWidth = Scale.strokeStrong,
                )
            }
        }
    }
}

/** A section title in sentence case. Marked as a heading for screen readers. */
@Composable
internal fun SectionHeader(
    text: String,
    modifier: Modifier = Modifier,
    trailing: (@Composable () -> Unit)? = null,
) {
    Row(
        modifier = modifier.fillMaxWidth().heightIn(min = Scale.target),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        Text(
            text = text,
            modifier = Modifier.weight(1f).semantics { heading() },
            style = MaterialTheme.typography.titleSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        trailing?.invoke()
    }
}

/** A full-width row that toggles a switch. The whole row is the touch target. */
@Composable
internal fun SwitchRow(
    text: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
    modifier: Modifier = Modifier,
    supporting: String? = null,
    enabled: Boolean = true,
) {
    val active = enabled && !LocalBusy.current
    Row(
        modifier =
            modifier
                .fillMaxWidth()
                .heightIn(min = Scale.control)
                .toggleable(checked, enabled = active, role = Role.Switch, onValueChange = onCheckedChange)
                .padding(vertical = Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.gap),
    ) {
        Column(Modifier.weight(1f)) {
            Text(text, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
            if (supporting != null) {
                Text(supporting, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
        Switch(checked = checked, onCheckedChange = null, enabled = active)
    }
}

internal enum class Style {
    Primary,
    Secondary,
    Link,
}

/** Resource-based button kept for existing callers; new code uses [PrimaryButton] or the stock M3 buttons. */
@Composable
internal fun Action(
    @StringRes label: Int,
    style: Style = Style.Primary,
    enabled: Boolean = true,
    tag: String? = null,
    onClick: () -> Unit,
) {
    val active = enabled && !LocalBusy.current
    val modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).let { if (tag != null) it.testTag(tag) else it }
    val text = stringResource(label)
    when (style) {
        Style.Primary -> {
            PrimaryButton(text, onClick, modifier, enabled = enabled)
        }

        Style.Secondary -> {
            OutlinedButton(onClick = onClick, modifier = modifier, enabled = active, shape = Scale.corner) {
                Text(text, style = MaterialTheme.typography.labelLarge)
            }
        }

        Style.Link -> {
            TextButton(onClick = onClick, modifier = modifier, enabled = active) {
                Text(text, style = MaterialTheme.typography.labelLarge)
            }
        }
    }
}

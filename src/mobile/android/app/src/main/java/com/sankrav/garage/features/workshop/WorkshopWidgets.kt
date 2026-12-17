package com.sankrav.garage.features.workshop

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.theme.Scale

/** The compiled label for a workshop role, or null for a role this version does not know. */
internal fun WorkshopRole.label(): Int? =
    when (this) {
        WorkshopRole.Owner -> R.string.roles_owner
        WorkshopRole.Manager -> R.string.roles_manager
        WorkshopRole.Adviser -> R.string.roles_adviser
        WorkshopRole.Mechanic -> R.string.roles_mechanic
        WorkshopRole.Unknown -> null
    }

/** Before the shell there is no top bar: the app name, Preferences and Sign out sit above the task. */
@Composable
internal fun AccountBar(
    onPreferences: () -> Unit,
    onSignOut: () -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth().heightIn(min = Scale.target),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = stringResource(R.string.app_name),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        IconButton(onClick = onPreferences, modifier = Modifier.size(Scale.target).testTag("preferences")) {
            Icon(painterResource(R.drawable.preferences), stringResource(R.string.preferences))
        }
        IconButton(onClick = onSignOut, modifier = Modifier.size(Scale.target).testTag("sign-out")) {
            Icon(painterResource(R.drawable.ic_logout), stringResource(R.string.app_sign_out))
        }
    }
}

@Composable
internal fun TaskTitle(
    title: String,
    supporting: String,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(
            text = title,
            modifier = Modifier.semantics { heading() },
            style = MaterialTheme.typography.headlineSmall,
            color = MaterialTheme.colorScheme.onSurface,
        )
        Text(supporting, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

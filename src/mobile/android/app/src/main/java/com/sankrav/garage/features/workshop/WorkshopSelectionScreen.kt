package com.sankrav.garage.features.workshop

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.auth.Account
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.theme.Scale

/**
 * Screen 6 before the shell: memberships exist but none is active. Nothing of a workshop shows until the chosen
 * membership is confirmed by the server, even when there is only one.
 */
@Composable
internal fun WorkshopSelectionRoute(
    model: WorkshopModel,
    account: Account,
    onPreferences: () -> Unit,
    onSignOut: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    CompositionLocalProvider(LocalBusy provides state.busy) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            LazyColumn(
                modifier = Modifier.widthIn(max = Scale.form).fillMaxWidth(),
                contentPadding = PaddingValues(vertical = Scale.sm),
            ) {
                item(key = "header") {
                    Column(Modifier.padding(start = Scale.gap, end = Scale.gap, bottom = Scale.field)) {
                        AccountBar(onPreferences, onSignOut)
                        TaskTitle(stringResource(R.string.workshop_select_title), stringResource(R.string.workshop_select_subtitle))
                    }
                }
                itemsIndexed(account.workshops, key = { _, workshop -> workshop.workshopId }) { index, workshop ->
                    if (index > 0) {
                        HorizontalDivider(
                            modifier = Modifier.padding(horizontal = Scale.gap),
                            thickness = Scale.divider,
                            color = MaterialTheme.colorScheme.outlineVariant,
                        )
                    }
                    WorkshopRow(workshop, selecting = state.selecting == workshop.workshopId) {
                        model.select(workshop.workshopId, activeId = null)
                    }
                }
            }
        }
    }
}

@Composable
private fun WorkshopRow(
    workshop: WorkshopSummary,
    selecting: Boolean,
    onSelect: () -> Unit,
) {
    val busy = LocalBusy.current
    ListItem(
        onClick = onSelect,
        enabled = !busy,
        modifier = Modifier.heightIn(min = Scale.control).testTag("workshop-" + workshop.workshopId),
        supportingContent = workshop.role.label()?.let { role -> { Text(stringResource(role)) } },
        trailingContent = {
            if (selecting) {
                CircularProgressIndicator(Modifier.size(Scale.iconLg), strokeWidth = Scale.strokeStrong)
            } else {
                Icon(painterResource(R.drawable.ic_chevron_right), null, Modifier.size(Scale.icon))
            }
        },
        colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surface),
    ) {
        Text(workshop.name, style = MaterialTheme.typography.titleMedium)
    }
}

/** The same choice as a sheet from the shell's top bar, shown only with more than one membership. */
@Composable
internal fun WorkshopSwitcherSheet(
    model: WorkshopModel,
    workspace: Workspace,
    onDismiss: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    val activeId = workspace.workshop.workshopId
    GarageSheet(onDismiss = { if (!state.busy) onDismiss() }, title = stringResource(R.string.workshop_select_title)) {
        CompositionLocalProvider(LocalBusy provides state.busy) {
            Column(Modifier.selectableGroup()) {
                workspace.account.workshops.forEach { workshop ->
                    val id = workshop.workshopId
                    OptionRow(
                        text = workshop.name,
                        selected = id == activeId,
                        onClick = { if (id == activeId) onDismiss() else model.select(id, activeId) },
                        modifier = Modifier.testTag("switch-" + id),
                        supporting =
                            if (id ==
                                activeId
                            ) {
                                stringResource(R.string.workshop_current)
                            } else {
                                workshop.role.label()?.let { stringResource(it) }
                            },
                        trailing = {
                            if (state.selecting ==
                                id
                            ) {
                                CircularProgressIndicator(Modifier.size(Scale.iconLg), strokeWidth = Scale.strokeStrong)
                            }
                        },
                    )
                }
            }
        }
    }
}

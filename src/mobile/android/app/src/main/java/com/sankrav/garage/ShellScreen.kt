package com.sankrav.garage

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.features.auth.PortalButton
import com.sankrav.garage.features.jobs.LocalJobSplit
import com.sankrav.garage.features.notes.NotesModel
import com.sankrav.garage.features.notes.QueueStrip
import com.sankrav.garage.features.workshop.WorkshopSwitcherSheet
import com.sankrav.garage.features.workshop.label
import com.sankrav.garage.theme.AdaptiveLayout
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.NavigationKind
import com.sankrav.garage.theme.PaneMode
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.SettingsScreen
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.resolveLayout
import com.sankrav.garage.theme.toneColors

/**
 * Screen 6: the workshop, the person and their role on top, then the destination in the regions the adaptive layout
 * resolves, with a bottom bar or a rail beside them. Destination content gets the layout in its own coordinates.
 */
@Composable
internal fun AppShell(
    state: GarageState,
    workspace: Workspace,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    fold: Fold?,
    snackbar: SnackbarHostState,
) {
    NoteConfirmation(features.tabs.notes, snackbar)
    val queue = observeEvidence(workspace, features, !state.offline)
    ObserveAlerts(workspace, features, onAction)
    val jobs by features.jobs.state.collectAsStateWithLifecycle()
    val split = rememberSaveable(workspace.epoch, jobs.detail != null) { mutableStateOf(false) }
    val jobOpen = state.destination == Destination.Jobs && jobs.detail != null && jobs.epoch == workspace.epoch
    val focused = jobOpen && fold == null
    val density = LocalDensity.current
    var barHeight by remember { mutableStateOf(Scale.none) }
    Column(Modifier.fillMaxSize()) {
        Column(Modifier.onSizeChanged { barHeight = with(density) { it.height.toDp() } }) {
            if (!focused) ShellTopBar(workspace, onAction)
            if (state.offline) OfflineStrip()
            QueueStrip(features.tabs.notes, workspace, queue, state.offline) { item ->
                onAction(ShellAction.Navigate(Destination.Jobs))
                features.tabs.open(features.jobs, item)
            }
        }
        BoxWithConstraints(Modifier.fillMaxWidth().weight(1f)) {
            val frame = jobFrame(DpSize(maxWidth, maxHeight), fold?.below(barHeight), density.fontScale, focused, split.value)
            val layout = frame.layout
            val region = contentRegion(layout)
            val unread = features.shell.alerts.state.unread
            if (frame.showNav) ShellNavigation(layout, Destination.visibleTo(workspace.role), state.destination, unread, onAction)
            Box(Modifier.pane(region).testTag("task")) {
                val local = frame.content(region, state.destination == Destination.Jobs && fold == null)
                CompositionLocalProvider(LocalAdaptiveLayout provides local, LocalJobSplit provides split.takeIf { frame.switchable }) {
                    when (state.destination) {
                        Destination.Jobs -> JobDestination(workspace, features, queue, onAction)
                        Destination.Alerts -> AlertsDestination(features, onAction)
                        Destination.Staff -> StaffDestination(workspace, features, snackbar)
                        Destination.Settings -> SettingsDestination(state, onAction, features, if (fold != null) local.primary else null)
                    }
                }
                SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter))
            }
        }
    }
    if (state.switcher) {
        WorkshopSwitcherSheet(features.workshop, workspace) { onAction(ShellAction.CloseSwitcher) }
    }
}

/** Only flat windows can span the fold. A physical hinge always keeps the resolved panes. */
private class JobFrame(
    val layout: AdaptiveLayout,
    val showNav: Boolean,
    val switchable: Boolean,
    val split: Boolean,
) {
    fun content(
        region: DpRect,
        flatJobs: Boolean,
    ): AdaptiveLayout =
        if (flatJobs && !split) {
            layout.copy(mode = PaneMode.Single, primary = region, companion = null).within(region)
        } else {
            layout.within(region)
        }
}

private fun jobFrame(
    size: DpSize,
    fold: Fold?,
    fontScale: Float,
    focused: Boolean,
    split: Boolean,
): JobFrame {
    val normal = resolveLayout(size, fold, fontScale)
    val switchable = focused && normal.list != null
    val paired = switchable && split
    val navigation = !focused || paired
    val layout = if (navigation) normal else resolveLayout(size, null, fontScale, navigation = false)
    return JobFrame(layout, navigation, switchable, paired)
}

@Composable
private fun ShellTopBar(
    workspace: Workspace,
    onAction: (ShellAction) -> Unit,
) {
    val canSwitch = workspace.account.workshops.size > 1
    val role = workspace.role.label()?.let { stringResource(it) }
    val switchLabel = stringResource(R.string.nav_switch_workshop)
    Column(Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).padding(start = Scale.gap, end = Scale.xs),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier =
                    Modifier
                        .weight(1f)
                        .heightIn(min = Scale.target)
                        .then(
                            if (canSwitch) {
                                Modifier
                                    .clickable(onClickLabel = switchLabel, role = Role.Button) { onAction(ShellAction.OpenSwitcher) }
                                    .testTag("workshop-switcher")
                            } else {
                                Modifier
                            },
                        ).padding(vertical = Scale.xs),
                verticalArrangement = Arrangement.Center,
            ) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                    Text(
                        text = workspace.workshop.name,
                        modifier = Modifier.weight(1f, fill = false),
                        style = MaterialTheme.typography.titleMedium,
                        color = MaterialTheme.colorScheme.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    if (canSwitch) Icon(painterResource(R.drawable.ic_expand_more), null, Modifier.size(Scale.icon))
                }
                Text(
                    text =
                        if (role ==
                            null
                        ) {
                            workspace.user.displayName
                        } else {
                            stringResource(R.string.shell_user_role, workspace.user.displayName, role)
                        },
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            IconButton(onClick = { onAction(ShellAction.SignOut) }, modifier = Modifier.size(Scale.target).testTag("sign-out")) {
                Icon(painterResource(R.drawable.ic_logout), stringResource(R.string.app_sign_out))
            }
        }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
    }
}

@Composable
private fun ShellNavigation(
    layout: AdaptiveLayout,
    destinations: List<Destination>,
    selected: Destination,
    unread: Int,
    onAction: (ShellAction) -> Unit,
) {
    val line = MaterialTheme.colorScheme.outlineVariant
    val surface = MaterialTheme.colorScheme.surface
    val label = stringResource(R.string.nav_primary)
    Box(Modifier.pane(layout.navigation).testTag("navigation").semantics { contentDescription = label }) {
        when (layout.navigationKind) {
            NavigationKind.BottomBar -> {
                Column(Modifier.fillMaxSize()) {
                    HorizontalDivider(thickness = Scale.divider, color = line)
                    NavigationBar(
                        Modifier.weight(1f),
                        containerColor = surface,
                        tonalElevation = Scale.none,
                        windowInsets = WindowInsets(0),
                    ) {
                        destinations.forEach { destination ->
                            NavigationBarItem(
                                selected = destination == selected,
                                onClick = { onAction(ShellAction.Navigate(destination)) },
                                icon = { DestinationIcon(destination, unread) },
                                label = { Text(stringResource(destination.label), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                                modifier = Modifier.testTag("nav-" + destination.name),
                            )
                        }
                    }
                }
            }

            NavigationKind.Rail -> {
                Row(Modifier.fillMaxSize()) {
                    // The first item keeps a clear gap below the top bar's divider instead of touching it.
                    NavigationRail(
                        Modifier.weight(1f).padding(top = Scale.field),
                        containerColor = surface,
                        windowInsets = WindowInsets(0),
                    ) {
                        destinations.forEach { destination ->
                            NavigationRailItem(
                                selected = destination == selected,
                                onClick = { onAction(ShellAction.Navigate(destination)) },
                                icon = { DestinationIcon(destination, unread) },
                                label = { Text(stringResource(destination.label), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                                modifier = Modifier.testTag("nav-" + destination.name),
                            )
                        }
                    }
                    VerticalDivider(thickness = Scale.divider, color = line)
                }
            }
        }
    }
}

/** Honest connectivity: opening jobs and changing status need the network, so say so before anyone tries. */
@Composable
private fun OfflineStrip() {
    val tone = toneColors(Tone.Warning)
    Column(
        modifier =
            Modifier
                .fillMaxWidth()
                .background(tone.container)
                .padding(horizontal = Scale.gap, vertical = Scale.sm)
                .semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite },
    ) {
        Text(stringResource(R.string.shell_offline), style = MaterialTheme.typography.titleSmall, color = tone.content)
        Text(stringResource(R.string.shell_offline_hint), style = MaterialTheme.typography.bodySmall, color = tone.content)
    }
    HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
}

/** Preferences (screen 17) inside the shell. On a fold it keeps to [region], clear of the hinge. */
@Composable
private fun SettingsDestination(
    state: GarageState,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    region: DpRect?,
) {
    val account by features.auth.state.collectAsStateWithLifecycle()
    val appearance = state.appearance ?: return
    Box(if (region != null) Modifier.pane(region) else Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        SettingsScreen(
            appearance = appearance,
            update = { onAction(ShellAction.UpdateAppearance(it)) },
            dismiss = { onAction(ShellAction.Navigate(Destination.start)) },
            account = { PortalButton(account.portal, devices = true) },
        )
    }
}

/** Everything but navigation: the single region, or both panes and the hinge between them. */
private fun contentRegion(layout: AdaptiveLayout): DpRect {
    val primary = layout.primary
    val companion = layout.companion ?: return primary
    if (layout.mode == PaneMode.Single) return primary
    return DpRect(
        minOf(primary.left, companion.left),
        minOf(primary.top, companion.top),
        maxOf(primary.right, companion.right),
        maxOf(primary.bottom, companion.bottom),
    )
}

/** The fold in the coordinates of content that starts [offset] below the window content's top. */
private fun Fold.below(offset: Dp) = copy(bounds = DpRect(bounds.left, bounds.top - offset, bounds.right, bounds.bottom - offset))

@Composable
private fun NoteConfirmation(
    model: NotesModel,
    snackbar: SnackbarHostState,
) {
    val id = model.queued ?: return
    val text = stringResource(R.string.note_queued)
    LaunchedEffect(id) {
        snackbar.showSnackbar(text)
        model.shown(id)
    }
}

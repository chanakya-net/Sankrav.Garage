package com.sankrav.garage

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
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
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.FilledTonalButton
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
import androidx.compose.material3.Surface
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
import androidx.compose.ui.draw.clip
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
import com.sankrav.garage.core.ui.GarageSheet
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
 * Screen 6: workshop switcher pill + account avatar on top, adaptive bottom bar or rail, and the active destination.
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
    var accountOpen by rememberSaveable(workspace.epoch) { mutableStateOf(false) }
    val jobOpen = state.destination == Destination.Jobs && jobs.detail != null && jobs.epoch == workspace.epoch
    val focused = jobOpen && fold == null
    val density = LocalDensity.current
    var barHeight by remember { mutableStateOf(Scale.none) }
    Column(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background)) {
        Column(Modifier.onSizeChanged { barHeight = with(density) { it.height.toDp() } }) {
            if (!focused) ShellTopBar(workspace, features.shell.alerts.state.unread, onAction) { accountOpen = true }
            if (state.offline) OfflineStrip()
            QueueStrip(features.tabs.notes, workspace, queue.orEmpty(), state.offline) { item ->
                onAction(ShellAction.Navigate(Destination.Jobs))
                features.tabs.open(features.jobs, item)
            }
        }
        ShellBody(state, workspace, onAction, features, fold?.below(barHeight), ShellBodyContext(focused, split, queue, snackbar))
    }
    if (state.switcher) WorkshopSwitcherSheet(features.workshop, workspace) { onAction(ShellAction.CloseSwitcher) }
    if (accountOpen) AccountSheet(workspace, features, { accountOpen = false }) { onAction(ShellAction.SignOut) }
}

private class ShellBodyContext(
    val focused: Boolean,
    val split: androidx.compose.runtime.MutableState<Boolean>,
    val queue: List<com.sankrav.garage.core.outbox.OutboxItem>?,
    val snackbar: SnackbarHostState,
)

@Composable
private fun androidx.compose.foundation.layout.ColumnScope.ShellBody(
    state: GarageState,
    workspace: Workspace,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    fold: Fold?,
    ctx: ShellBodyContext,
) {
    val density = LocalDensity.current
    BoxWithConstraints(Modifier.fillMaxWidth().weight(1f)) {
        val frame = jobFrame(DpSize(maxWidth, maxHeight), fold, density.fontScale, ctx.focused, ctx.split.value)
        val layout = frame.layout
        val region = contentRegion(layout)
        val unread = features.shell.alerts.state.unread
        if (frame.showNav) ShellNavigation(layout, Destination.visibleTo(workspace.role), state.destination, unread, onAction)
        Box(Modifier.pane(region).testTag("task")) {
            val local = frame.content(region, state.destination == Destination.Jobs && fold == null)
            CompositionLocalProvider(LocalAdaptiveLayout provides local, LocalJobSplit provides ctx.split.takeIf { frame.switchable }) {
                when (state.destination) {
                    Destination.Jobs -> JobDestination(workspace, features, ctx.queue, onAction)
                    Destination.Alerts -> AlertsDestination(features, onAction)
                    Destination.Staff -> StaffDestination(workspace, features, ctx.snackbar)
                    Destination.Settings -> SettingsDestination(state, onAction, features, if (fold != null) local.primary else null)
                }
            }
            SnackbarHost(ctx.snackbar, Modifier.align(Alignment.BottomCenter))
        }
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
    unread: Int,
    onAction: (ShellAction) -> Unit,
    onAccount: () -> Unit,
) {
    val canSwitch = workspace.account.workshops.size > 1
    val role = workspace.role.label()?.let { stringResource(it) }
    val switchLabel = stringResource(R.string.nav_switch_workshop)
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), color = scheme.surfaceContainerLowest) {
        Column(Modifier.fillMaxWidth()) {
            Row(
                modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).padding(horizontal = Scale.gap, vertical = Scale.sm),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(Scale.field),
            ) {
                WorkshopIdentityRow(workspace, role, canSwitch, switchLabel, Modifier.weight(1f)) {
                    onAction(ShellAction.OpenSwitcher)
                }
                if (Destination.Alerts.visibleTo(workspace.role)) {
                    val alerts = stringResource(R.string.nav_alerts)
                    IconButton(
                        onClick = { onAction(ShellAction.Navigate(Destination.Alerts)) },
                        modifier = Modifier.semantics { contentDescription = alerts },
                    ) { DestinationIcon(Destination.Alerts, unread) }
                }
                AccountAvatar(workspace.user.displayName, onAccount)
            }
            HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
        }
    }
}

@Composable
private fun WorkshopIdentityRow(
    workspace: Workspace,
    role: String?,
    canSwitch: Boolean,
    switchLabel: String,
    modifier: Modifier,
    onSwitch: () -> Unit,
) {
    val tap =
        if (canSwitch) {
            Modifier
                .clip(Scale.tile)
                .clickable(onClickLabel = switchLabel, role = Role.Button, onClick = onSwitch)
                .testTag("workshop-switcher")
        } else {
            Modifier
        }
    Row(
        modifier = modifier.heightIn(min = Scale.target).then(tap).padding(end = Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        Image(
            painterResource(R.drawable.brand_symbol),
            contentDescription = null,
            modifier = Modifier.size(Scale.avatar).clip(Scale.corner),
        )
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.Center) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(
                    text = workspace.workshop.name,
                    modifier = Modifier.weight(1f, fill = false),
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (canSwitch) {
                    Icon(
                        painterResource(R.drawable.ic_expand_more),
                        contentDescription = null,
                        modifier = Modifier.size(Scale.icon),
                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
            Text(
                text =
                    if (role == null) {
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
    }
}

@Composable
private fun AccountAvatar(
    displayName: String,
    onClick: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        onClick = onClick,
        modifier = Modifier.size(Scale.target).padding(Scale.xs).testTag("account-menu"),
        shape = Scale.pill,
        color = scheme.primaryContainer,
        contentColor = scheme.onPrimaryContainer,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Box(
            Modifier.fillMaxSize().semantics { contentDescription = displayName },
            contentAlignment = Alignment.Center,
        ) {
            Text(initialsOf(displayName), style = MaterialTheme.typography.labelLarge, maxLines = 1)
        }
    }
}

private fun initialsOf(name: String): String {
    val parts = name.trim().split(' ').filter { it.isNotBlank() }
    val letters =
        parts
            .take(2)
            .map { String(Character.toChars(it.codePointAt(0))).uppercase() }
            .joinToString("")
    return letters.ifEmpty { "?" }
}

@Composable
private fun AccountSheet(
    workspace: Workspace,
    features: FeatureModels,
    onDismiss: () -> Unit,
    onSignOut: () -> Unit,
) {
    val role = workspace.role.label()?.let { stringResource(it) }
    val scheme = MaterialTheme.colorScheme
    val danger = toneColors(Tone.Danger)
    GarageSheet(onDismiss = onDismiss, title = workspace.user.displayName) {
        Surface(Modifier.fillMaxWidth(), shape = Scale.tile, color = scheme.primaryContainer) {
            Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(workspace.workshop.name, style = MaterialTheme.typography.titleMedium, color = scheme.onPrimaryContainer)
                if (role != null) Text(role, style = MaterialTheme.typography.bodyMedium, color = scheme.onPrimaryContainer)
            }
        }
        PortalButton(features.auth, devices = true)
        FilledTonalButton(
            onClick = {
                onDismiss()
                onSignOut()
            },
            modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("sign-out"),
            shape = Scale.corner,
            colors = ButtonDefaults.filledTonalButtonColors(containerColor = danger.container, contentColor = danger.content),
        ) {
            Icon(painterResource(R.drawable.ic_logout), contentDescription = null, modifier = Modifier.size(Scale.icon))
            Text(stringResource(R.string.app_sign_out), Modifier.padding(start = Scale.sm))
        }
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
    val surface = MaterialTheme.colorScheme.surfaceContainerLowest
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
    val appearance = state.appearance ?: return
    Box(if (region != null) Modifier.pane(region) else Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        SettingsScreen(
            appearance = appearance,
            update = { onAction(ShellAction.UpdateAppearance(it)) },
            dismiss = null,
            account = { PortalButton(features.auth, devices = true) },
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
internal fun Fold.below(offset: Dp) = copy(bounds = DpRect(bounds.left, bounds.top - offset, bounds.right, bounds.bottom - offset))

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

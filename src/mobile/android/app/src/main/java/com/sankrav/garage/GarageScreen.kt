package com.sankrav.garage

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.adaptive.currentWindowAdaptiveInfoV2
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTagsAsResourceId
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.notifications.PushRegistration
import com.sankrav.garage.core.ui.textOf
import com.sankrav.garage.features.alerts.AlertTaps
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.auth.AuthCompanion
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.auth.AuthRoute
import com.sankrav.garage.features.auth.PortalButton
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeRoute
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.photos.IntakePhotos
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.workshop.WorkshopModel
import com.sankrav.garage.features.workshop.WorkshopSelectionRoute
import com.sankrav.garage.features.workshop.WorkshopSetupRoute
import com.sankrav.garage.theme.AdaptiveLayout
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.SettingsScreen
import com.sankrav.garage.theme.resolveLayout
import kotlinx.coroutines.delay
import java.time.Duration
import java.time.Instant

/** The feature state owners the root composes, created once per activity and kept across configuration changes. */
@Stable
internal class FeatureModels(
    val auth: AuthModel,
    val workshop: WorkshopModel,
    val jobs: JobsModel,
    val intake: IntakeModel,
    val tabs: JobFeatures,
    val shell: ShellFeatures,
)

/** Workspace-level destinations beside the job book, and the push state the shell shows. */
internal class ShellFeatures(
    val alerts: AlertsModel,
    val staff: StaffModel,
    val push: PushRegistration,
    /** A notification tap waiting for its workspace. Offered by the activity; the shell takes it once. */
    val taps: AlertTaps,
) {
    fun reset() {
        alerts.reset()
        staff.reset()
    }
}

/** System bars and cutouts. The keyboard is handled inside each pane so it never collapses the adaptive layout. */
@Composable
private fun chrome(): WindowInsets = WindowInsets.systemBars.union(WindowInsets.displayCutout)

@Composable
internal fun GarageScreen(
    state: GarageState,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
) {
    val appearance = state.appearance ?: return Splash(progress = false)
    GarageTheme(appearance) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.surface) {
            Box(
                Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(chrome())
                    .semantics { testTagsAsResourceId = true },
            ) {
                WindowContent(state, onAction, features, currentFold())
            }
        }
    }
}

@Composable
internal fun currentFold(): Fold? {
    val posture = currentWindowAdaptiveInfoV2().windowPosture
    val hinge = posture.hingeList.firstOrNull { it.isSeparating || it.isOccluding || !it.isFlat } ?: return null
    val padding = chrome().asPaddingValues()
    val left = padding.calculateLeftPadding(LocalLayoutDirection.current)
    val top = padding.calculateTopPadding()
    val rect =
        with(LocalDensity.current) {
            DpRect(
                hinge.bounds.left.toDp() - left,
                hinge.bounds.top.toDp() - top,
                hinge.bounds.right.toDp() - left,
                hinge.bounds.bottom.toDp() - top,
            )
        }
    return Fold(rect, hinge.isVertical)
}

/** Everything inside the system bars. [fold] is in this content's coordinates. */
@Composable
internal fun WindowContent(
    state: GarageState,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    fold: Fold?,
) {
    BackHandler(enabled = state.canGoBack) { onAction(ShellAction.Back) }
    val snackbar = remember { SnackbarHostState() }
    val notice = state.notice
    val message = notice?.let { textOf(it.text) }
    LaunchedEffect(notice?.id) {
        if (notice != null && message != null) {
            snackbar.showSnackbar(message)
            onAction(ShellAction.NoticeShown(notice.id))
        }
    }
    SwitchFailureNotice(features.workshop, snackbar)
    val workspace = state.workspace
    val density = LocalDensity.current
    var offset by remember { mutableStateOf(Scale.none) }
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.onSizeChanged { offset = with(density) { it.height.toDp() } }) { AccountStatus(features) }
        val adjusted = fold?.below(offset)
        Box(Modifier.fillMaxWidth().weight(1f)) {
            when {
                state.preferences -> Preferences(state, onAction, adjusted)
                workspace != null -> ActiveContent(state, workspace, onAction, features, adjusted, snackbar)
                else -> SessionContent(state, onAction, features, adjusted)
            }
            if (workspace == null || state.intake) {
                SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter).imePadding())
            }
        }
    }
    val auth by features.auth.state.collectAsStateWithLifecycle()
    val ownerMessage = auth.message?.takeIf { state.session !is SessionState.SignedOut && state.session !is SessionState.Restoring }
    val ownerText = ownerMessage?.let { stringResource(it) }
    LaunchedEffect(ownerText) {
        if (ownerText != null) {
            snackbar.showSnackbar(ownerText)
            features.auth.clearMessage()
        }
    }
    SignOutDialog(state.signOut, onAction)
}

/** A workshop switch the server never processed: the previous workshop is still open, so say why nothing changed. */
@Composable
private fun SwitchFailureNotice(
    workshop: WorkshopModel,
    snackbar: SnackbarHostState,
) {
    val state by workshop.state.collectAsStateWithLifecycle()
    val message = state.switchError?.let { textOf(it) }
    LaunchedEffect(message) {
        if (message != null) {
            snackbar.showSnackbar(message)
            workshop.switchErrorShown()
        }
    }
}

@Composable
private fun AccountStatus(features: FeatureModels) {
    val paused by features.auth.paused.collectAsStateWithLifecycle()
    val deadline = paused ?: return
    LaunchedEffect(deadline) {
        do {
            delay((Duration.between(Instant.now(), deadline).toMillis() + 1).coerceAtLeast(1_000))
        } while (deadline.isAfter(Instant.now()))
        features.auth.resume()
    }
    Surface(color = MaterialTheme.colorScheme.secondaryContainer) {
        Text(stringResource(R.string.sso_paused), Modifier.fillMaxWidth().padding(Scale.sm))
    }
}

@Composable
private fun SessionContent(
    state: GarageState,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    fold: Fold?,
) {
    val preferences = { onAction(ShellAction.OpenPreferences) }
    val signOut = { onAction(ShellAction.SignOut) }
    when (val session = state.session) {
        SessionState.Restoring -> {
            Splash(progress = true)
        }

        is SessionState.Locked -> {
            TaskFrame(fold) { LockedContent(session, state.retrying, onAction) }
        }

        is SessionState.SignedOut -> {
            TaskFrame(fold, companion = { AuthCompanion() }) {
                AuthRoute(features.auth, reason = session.reason, onPreferences = preferences)
            }
        }

        else -> {
            WorkshopContent(session, features, preferences, signOut, fold)
        }
    }
}

@Composable
private fun WorkshopContent(
    session: SessionState,
    features: FeatureModels,
    onPreferences: () -> Unit,
    onSignOut: () -> Unit,
    fold: Fold?,
) {
    when (session) {
        is SessionState.NeedsWorkshopSetup -> {
            TaskFrame(fold) { WorkshopSetupRoute(features.workshop, session.epoch, onPreferences, onSignOut) }
        }

        is SessionState.NeedsWorkshopSelection -> {
            TaskFrame(fold) { WorkshopSelectionRoute(features.workshop, session.account, onPreferences, onSignOut) }
        }

        else -> {}
    }
}

@Composable
private fun ActiveContent(
    state: GarageState,
    workspace: Workspace,
    onAction: (ShellAction) -> Unit,
    features: FeatureModels,
    fold: Fold?,
    snackbar: SnackbarHostState,
) {
    val jobs by features.jobs.state.collectAsStateWithLifecycle()
    val onDocuments = !state.intake && state.destination == Destination.Jobs && jobs.detail?.tab == JobTab.Documents
    LaunchedEffect(onDocuments) {
        if (!onDocuments) features.tabs.documents.cancelAutoSend()
    }
    if (state.intake) {
        AdaptiveFrame(fold) {
            IntakeRoute(
                model = features.intake,
                photos = { target, next -> IntakePhotos(features.tabs.photos, workspace, target, next) },
                workspace = workspace,
                onClose = { onAction(ShellAction.CloseIntake) },
                onFinished = { onAction(ShellAction.IntakeDone(it)) },
            )
        }
    } else {
        AppShell(state, workspace, onAction, features, fold, snackbar)
    }
}

/** Preferences (screen 17) before sign-in or from a setup screen: one region clear of any hinge. */
@Composable
private fun Preferences(
    state: GarageState,
    onAction: (ShellAction) -> Unit,
    fold: Fold?,
) {
    val appearance = state.appearance ?: return
    TaskFrame(fold) {
        SettingsScreen(
            appearance = appearance,
            update = { onAction(ShellAction.UpdateAppearance(it)) },
            dismiss = { onAction(ShellAction.ClosePreferences) },
        )
    }
}

/**
 * A full-window task without app navigation. With [companion] the resolved two-pane layout shows it beside the task;
 * without one the task gets a single region clear of the hinge.
 */
@Composable
private fun TaskFrame(
    fold: Fold?,
    companion: (@Composable () -> Unit)? = null,
    content: @Composable () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val size = DpSize(maxWidth, maxHeight)
        val layout = resolveLayout(size, fold, LocalDensity.current.fontScale, controlsFit = companion != null, navigation = false)
        CompositionLocalProvider(LocalAdaptiveLayout provides layout) {
            val side = layout.companion
            if (companion != null && side != null) {
                Box(
                    Modifier
                        .pane(side)
                        .background(MaterialTheme.colorScheme.surfaceContainerLow)
                        .testTag("companion"),
                ) { companion() }
            }
            Box(Modifier.pane(layout.primary).testTag("task")) { content() }
        }
    }
}

/** A full-window feature that places its own panes from [LocalAdaptiveLayout], such as intake. */
@Composable
private fun AdaptiveFrame(
    fold: Fold?,
    content: @Composable () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxSize().testTag("task")) {
        val layout = resolveLayout(DpSize(maxWidth, maxHeight), fold, LocalDensity.current.fontScale, navigation = false)
        CompositionLocalProvider(LocalAdaptiveLayout provides layout, content = content)
    }
}

internal fun Modifier.pane(rect: DpRect) = offset(rect.left, rect.top).size(rect.right - rect.left, rect.bottom - rect.top)

/** The same layout in coordinates relative to [region], for content placed inside that region. */
internal fun AdaptiveLayout.within(region: DpRect): AdaptiveLayout {
    fun DpRect.shift() = DpRect(left - region.left, top - region.top, right - region.left, bottom - region.top)
    return copy(navigation = navigation.shift(), primary = primary.shift(), companion = companion?.shift())
}

/** The brand mark while appearance loads (before the theme exists) and while a remembered session is restored. */
@Composable
private fun Splash(progress: Boolean) {
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(Scale.gap)) {
            Image(painterResource(R.drawable.brand_symbol), null, Modifier.size(Scale.hero))
            if (progress) LinearProgressIndicator(Modifier.width(Scale.hero).padding(horizontal = Scale.sm))
        }
    }
}

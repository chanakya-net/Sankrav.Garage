package com.sankrav.garage.features.intake

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.exclude
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.DpRect
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.customers.CustomerSheetHost
import com.sankrav.garage.core.customers.textOf
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.PaneMode
import com.sankrav.garage.theme.Scale

/** Emitted exactly once per confirmed intake. */
internal data class IntakeFinished(
    val jobId: String,
)

/**
 * The full-screen New job task. Leaving keeps the draft. System back goes from the details to the picker, then out.
 * [onFinished] fires once per opened job, even across recreation.
 */
@Composable
internal fun IntakeRoute(
    model: IntakeModel,
    workspace: Workspace,
    onClose: () -> Unit,
    onFinished: (IntakeFinished) -> Unit,
    photos: @Composable (String, () -> Unit) -> Unit,
) {
    if (workspace.role !in DESK_ROLES) {
        // Mechanics cannot open jobs (the server refuses too); never show them customer data here.
        val close by rememberUpdatedState(onClose)
        LaunchedEffect(workspace) { close() }
        return
    }
    LaunchedEffect(model, workspace) { model.start(workspace) }
    val state by model.state.collectAsStateWithLifecycle()
    val sheet by model.sheet.collectAsStateWithLifecycle()
    val finished by rememberUpdatedState(onFinished)
    LaunchedEffect(model, state.finished) { model.takeFinished()?.let(finished) }
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { model.flush() }
    val snacks = remember { SnackbarHostState() }
    val pending = state.snack
    val snack = pending?.let { textOf(it) }
    LaunchedEffect(model, pending) {
        // Clear only after showing: clearing first changes the key and cancels the snackbar it just started.
        if (pending == null || snack == null) return@LaunchedEffect
        try {
            snacks.showSnackbar(snack)
        } finally {
            model.snackShown(pending)
        }
    }
    val close = { if (model.leave()) onClose() }
    IntakeScreen(
        photos = photos,
        state = state,
        actions = model,
        navigation =
            IntakeNavigation(
                onBack = { if (!model.back()) close() },
                onClose = close,
                onJobBook = {
                    model.reviewReusedKey()
                    close()
                },
            ),
    )
    Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing), contentAlignment = Alignment.BottomCenter) {
        SnackbarHost(snacks, Modifier.padding(bottom = Scale.hero))
    }
    model.sheetHandler?.let { CustomerSheetHost(sheet, it, workspace.workshop.name) }
}

/** Where the intake can go: one step back, out of the task (keeping the draft), or to the Job Book. */
internal data class IntakeNavigation(
    val onBack: () -> Unit,
    val onClose: () -> Unit,
    val onJobBook: () -> Unit,
)

/**
 * Screens 8 and 9. One region shows the current step; split windows keep the customer search beside the selected
 * vehicle's intake form. Each pane keeps one call site in every layout, so folding moves it without losing focus,
 * scroll or the text cursor.
 */
@Composable
internal fun IntakeScreen(
    state: IntakeState,
    actions: IntakeActions,
    navigation: IntakeNavigation,
    modifier: Modifier = Modifier,
    posture: Fold? = null,
    photos: @Composable (String, () -> Unit) -> Unit = { _, _ -> },
) {
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Column(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing.exclude(WindowInsets.ime))) {
            IntakeStepBar(state.step)
            val finishing = state.step == IntakeStep.Photos || state.step == IntakeStep.Estimate
            IntakePanes(controlsFit = !finishing, modifier = Modifier.weight(1f), posture = posture) { layout ->
                if (finishing) {
                    BackHandler(onBack = navigation.onBack)
                    Box(Modifier.region(layout.primary).imePadding()) {
                        IntakeFinishPane(state, actions, navigation, photos)
                    }
                    return@IntakePanes
                }
                val companion = layout.companion.takeIf { layout.mode != PaneMode.Single }
                BackHandler(onBack = if (companion != null) navigation.onClose else navigation.onBack)
                val detailsOnly = companion == null && state.step == IntakeStep.Details && state.selected
                (companion ?: layout.primary.takeUnless { detailsOnly })?.let { region ->
                    PickerRegion(state, actions, navigation, region, split = companion != null, tabletop = layout.mode == PaneMode.Tabletop)
                }
                if (companion != null || detailsOnly) DetailsRegion(state, actions, navigation, layout.primary, split = companion != null)
                if (companion != null && layout.mode == PaneMode.TwoPane) {
                    VerticalDivider(
                        Modifier.offset(companion.right, companion.top).fillMaxHeight(),
                        color = MaterialTheme.colorScheme.outlineVariant,
                    )
                }
            }
        }
    }
}

@Composable
private fun PickerRegion(
    state: IntakeState,
    actions: IntakeActions,
    navigation: IntakeNavigation,
    region: DpRect,
    split: Boolean,
    tabletop: Boolean,
) {
    // The keyboard rises from the bottom edge, which the upper tabletop region never touches.
    Box(Modifier.region(region).then(if (split && tabletop) Modifier else Modifier.imePadding())) {
        val title = if (split) R.string.intake_title else R.string.intake_step_customer
        PickerPane(state, actions) { IntakeTopBar(title, close = true, if (split) navigation.onClose else navigation.onBack) }
    }
}

@Composable
private fun DetailsRegion(
    state: IntakeState,
    actions: IntakeActions,
    navigation: IntakeNavigation,
    region: DpRect,
    split: Boolean,
) {
    Box(Modifier.region(region).imePadding().testTag("intake-details-pane")) {
        when {
            !state.selected -> {
                ChooseVehicleHint()
            }

            split -> {
                DetailsPane(state, actions, DetailsChrome(showChange = false, navigation.onJobBook))
            }

            else -> {
                DetailsPane(
                    state,
                    actions,
                    DetailsChrome(showChange = true, navigation.onJobBook) { DetailsTopBar(state.frozen, navigation.onBack) },
                )
            }
        }
    }
}

@Composable
private fun DetailsTopBar(
    frozen: Boolean,
    onBack: () -> Unit,
) = IntakeTopBar(R.string.intake_step_intake, close = frozen, onBack)

/** Flat top bar: the step in words and the way back. Close keeps the draft. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun IntakeTopBar(
    title: Int,
    close: Boolean,
    onBack: () -> Unit,
) {
    TopAppBar(
        title = { Text(stringResource(title), style = MaterialTheme.typography.titleLarge) },
        navigationIcon = {
            IconButton(onClick = onBack, modifier = Modifier.testTag("intake-back")) {
                Icon(
                    painterResource(R.drawable.ic_arrow_back),
                    contentDescription = stringResource(if (close) R.string.app_close else R.string.back),
                )
            }
        },
        windowInsets = WindowInsets(0),
        colors = TopAppBarDefaults.topAppBarColors(containerColor = MaterialTheme.colorScheme.surface),
    )
}

@Composable
private fun ChooseVehicleHint() {
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopStart) {
        EmptyState(
            title = stringResource(R.string.intake_step_intake),
            body = stringResource(R.string.intake_subtitle),
        )
    }
}

private val DESK_ROLES = setOf(WorkshopRole.Owner, WorkshopRole.Manager, WorkshopRole.Adviser)

/** Clean 4-step progress strip across Customer, Details, Photos and Estimate. */
@Composable
private fun IntakeStepBar(step: IntakeStep) {
    val active =
        when (step) {
            IntakeStep.Pick -> 1
            IntakeStep.Details -> 2
            IntakeStep.Photos -> 3
            IntakeStep.Estimate -> 4
        }
    val scheme = MaterialTheme.colorScheme
    val stepDescription = stringResource(R.string.photos_guide_step, active.toString(), INTAKE_TOTAL_STEPS.toString())
    Row(
        Modifier
            .fillMaxWidth()
            .background(scheme.surfaceContainerLowest)
            .padding(horizontal = Scale.gap, vertical = Scale.xs)
            .semantics(mergeDescendants = true) { contentDescription = stepDescription },
        horizontalArrangement = Arrangement.spacedBy(Scale.xs),
    ) {
        repeat(INTAKE_TOTAL_STEPS) { index ->
            val filled = index < active
            Box(
                Modifier
                    .weight(1f)
                    .height(Scale.xs)
                    .background(if (filled) scheme.primary else scheme.surfaceContainerHigh, Scale.pill),
            )
        }
    }
}

private const val INTAKE_TOTAL_STEPS = 4

/** Places a pane at its resolved region inside [IntakePanes]. */
internal fun Modifier.region(rect: DpRect) = offset(rect.left, rect.top).size(rect.right - rect.left, rect.bottom - rect.top)

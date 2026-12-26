package com.sankrav.garage.features.staff

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.VerticalDivider
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.DpRect
import com.sankrav.garage.R
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.favourites.FavouritesPane
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.KeyboardClearColumn
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/**
 * Screen 16. A hub that drills into one section on a phone; sections beside their content on a fold or tablet. In
 * tabletop posture everything stays in the region below the hinge.
 */
@Composable
internal fun StaffScreen(
    model: StaffModel,
    workspace: Workspace,
    snackbar: SnackbarHostState,
) {
    LaunchedEffect(workspace.epoch, workspace.role) { model.bind(workspace) }
    StaffNotice(model, snackbar)
    val state = model.state
    val layout = LocalAdaptiveLayout.current
    val list = layout?.list
    val detail = layout?.detail
    val frame = layout?.primary?.let { Modifier.region(it) } ?: Modifier.fillMaxSize()
    CompositionLocalProvider(LocalBusy provides state.busy) {
        Box(Modifier.fillMaxSize()) {
            when {
                state.members == null && state.loadFailed -> LoadFailed(model, frame)
                state.members == null -> ListSkeleton(stringResource(R.string.app_loading), frame)
                list != null && detail != null -> SplitPanes(model, list, detail)
                state.open -> SectionPane(model, frame, header = true)
                else -> Column(frame.verticalScroll(rememberScrollState()).testTag("staff-hub")) { SectionHub(model) }
            }
        }
        state.removing?.let { member ->
            ConfirmDialog(
                text =
                    ConfirmText(
                        title = stringResource(R.string.staff_confirm_remove_title),
                        body = stringResource(R.string.staff_confirm_remove_message, member.displayName),
                        confirm = stringResource(R.string.staff_confirm_remove),
                        dismiss = stringResource(R.string.staff_cancel),
                    ),
                onConfirm = model::remove,
                onDismiss = model::dismissRemove,
            )
        }
    }
}

private fun Modifier.region(rect: DpRect) = offset(rect.left, rect.top).size(rect.right - rect.left, rect.bottom - rect.top)

@Composable
private fun LoadFailed(
    model: StaffModel,
    modifier: Modifier,
) {
    val state = model.state
    // Scrolls so the message, countdown and Retry stay reachable at the largest text size or beside the keyboard.
    Column(modifier.verticalScroll(rememberScrollState())) {
        CompositionLocalProvider(LocalBusy provides (state.busy || state.retryAt != null)) {
            ErrorState(stringResource(state.error ?: R.string.error_generic), stringResource(R.string.app_retry), model::reload)
        }
        Box(Modifier.padding(horizontal = Scale.gap)) { retryCountdown(state.retryAt) }
    }
}

@Composable
private fun SplitPanes(
    model: StaffModel,
    list: DpRect,
    detail: DpRect,
) {
    // A flat unfolded screen has no hinge between the panes, so a divider marks the edge.
    Row(Modifier.region(list).testTag("staff-sections")) {
        Column(Modifier.weight(1f).fillMaxHeight().verticalScroll(rememberScrollState())) { SectionList(model) }
        VerticalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
    }
    SectionPane(model, Modifier.region(detail))
}

@Composable
private fun StaffNotice(
    model: StaffModel,
    snackbar: SnackbarHostState,
) {
    val notice = model.state.notice ?: return
    val text = stringResource(notice)
    // Cleared only once shown (or replaced): clearing first would recompose this effect away and cancel the snackbar.
    LaunchedEffect(notice) {
        try {
            snackbar.showSnackbar(text)
        } finally {
            model.noticeShown(notice)
        }
    }
}

@Composable
private fun sectionLabel(section: StaffSection) =
    stringResource(
        when (section) {
            StaffSection.Team -> R.string.staff_section_team
            StaffSection.Ageing -> R.string.staff_ageing_title
            StaffSection.Documents -> R.string.staff_doc_settings_title
            StaffSection.Work -> R.string.staff_section_work
            StaffSection.Favourites -> R.string.work_favourites_title
        },
    )

@Composable
private fun StaffTitle() {
    Text(stringResource(R.string.staff_title), Modifier.padding(Scale.gap), style = MaterialTheme.typography.titleLarge)
}

/** Phone: every section as a crisp grouped card row with live summary context. */
@Composable
private fun SectionHub(model: StaffModel) {
    val scheme = MaterialTheme.colorScheme
    StaffTitle()
    Surface(
        Modifier.fillMaxWidth().padding(horizontal = Scale.gap),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth()) {
            StaffSection.entries.forEachIndexed { index, section ->
                if (index > 0) HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
                val summary = sectionSummary(section, model)
                ListItem(
                    onClick = { model.select(section) },
                    modifier = Modifier.testTag("staff-section-" + section.name),
                    supportingContent = summary?.let { { Text(it, style = MaterialTheme.typography.bodySmall) } },
                    trailingContent = { Icon(painterResource(R.drawable.ic_chevron_right), null, Modifier.size(Scale.icon)) },
                    colors = ListItemDefaults.colors(containerColor = scheme.surfaceContainerLowest),
                ) { Text(sectionLabel(section), style = MaterialTheme.typography.titleSmall) }
            }
        }
    }
}

@Composable
private fun sectionSummary(
    section: StaffSection,
    model: StaffModel,
): String? {
    val state = model.state
    return when (section) {
        StaffSection.Team -> {
            state.members?.let {
                stringResource(R.string.ui_count, stringResource(R.string.staff_members_heading), state.active.size.toString())
            }
        }

        StaffSection.Ageing -> {
            state.profile?.jobAgeingDays?.let { stringResource(R.string.jobs_ageing, it.toString()) }
        }

        StaffSection.Documents -> {
            state.documents?.linkDefaultDays?.let {
                stringResource(R.string.ui_count, stringResource(R.string.staff_doc_link_default_days), it.toString())
            }
        }

        StaffSection.Work -> {
            state.work?.approvalLinkDays?.let {
                stringResource(R.string.ui_count, stringResource(R.string.work_approval_link_days), it.toString())
            }
        }

        StaffSection.Favourites -> {
            null
        }
    }
}

/** Fold or tablet: the sections stay listed with the open one selected. */
@Composable
private fun SectionList(model: StaffModel) {
    StaffTitle()
    StaffSection.entries.forEach { section ->
        OptionRow(
            sectionLabel(section),
            section == model.state.section,
            { model.select(section) },
            Modifier.testTag("staff-section-" + section.name),
        )
    }
}

/** One section, scrolled on its own, pulled down to reload, kept clear of the keyboard. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SectionPane(
    model: StaffModel,
    modifier: Modifier,
    header: Boolean = false,
) {
    val state = model.state
    KeyboardClearColumn(modifier) {
        if (header) SectionTopBar(model)
        val favourites = state.section == StaffSection.Favourites
        val refreshing = if (favourites) model.favourites.state.busy else state.loading
        PullToRefreshBox(isRefreshing = refreshing, onRefresh = model::refresh, modifier = Modifier.weight(1f).fillMaxWidth()) {
            val scroll = key(state.section) { rememberScrollState() }
            Column(Modifier.fillMaxSize().verticalScroll(scroll)) { SectionBody(model) }
        }
    }
}

@Composable
private fun SectionTopBar(model: StaffModel) {
    BackHandler(onBack = model::back)
    Row(Modifier.fillMaxWidth().heightIn(min = Scale.control), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = model::back, modifier = Modifier.testTag("staff-back")) {
            Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back))
        }
        Text(sectionLabel(model.state.section), Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
    }
    HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
}

/** A staff request in flight or the server's Retry-After also holds favourite writes. */
@Composable
private fun StaffFavourites(model: StaffModel) {
    val state = model.state
    CompositionLocalProvider(LocalBusy provides (state.busy || state.retryAt != null)) { FavouritesPane(model.favourites) }
}

@Composable
private fun SectionBody(model: StaffModel) {
    val state = model.state
    Column(Modifier.fillMaxWidth().padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
        if (state.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
        state.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
        retryCountdown(state.retryAt)
        when (state.section) {
            StaffSection.Team -> TeamSection(model)
            StaffSection.Ageing -> AgeingSection(model)
            StaffSection.Documents -> DocumentDefaultsSection(model)
            StaffSection.Work -> WorkSettingsSection(model)
            StaffSection.Favourites -> StaffFavourites(model)
        }
    }
}

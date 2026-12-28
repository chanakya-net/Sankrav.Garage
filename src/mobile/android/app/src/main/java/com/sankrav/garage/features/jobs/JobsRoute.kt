package com.sankrav.garage.features.jobs

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.width
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.Scale

/**
 * The Job Book and the open job. Fills the content area the shell gives it (the window without navigation) and
 * splits it itself from [LocalAdaptiveLayout]: one pane shows the list or the job with system back, two panes show
 * the list beside the job. All state lives in [model], so a fold or unfold keeps selection, tab, sheets and edits.
 *
 * @param tabs Photos, Work, Documents and Notes tabs supplied by the root as their stages land.
 */
@Composable
internal fun JobsRoute(
    model: JobsModel,
    workspace: Workspace,
    onNewJob: () -> Unit,
    tabs: List<JobTabSlot> = emptyList(),
) {
    val state by model.state.collectAsStateWithLifecycle()
    LaunchedEffect(workspace, state.epoch) { if (state.epoch != workspace.epoch) model.bind(workspace) }
    val listState = rememberLazyListState()
    val snackbar = remember { SnackbarHostState() }
    NoticeEffect(state.notice, snackbar, model::noticeShown)
    // Never paint another workspace's jobs, even for the frame before the model binds the new one.
    if (state.epoch != workspace.epoch) {
        ListSkeleton(stringResource(R.string.app_loading))
        return
    }
    val layout = LocalAdaptiveLayout.current
    val list = layout?.list
    val detail = layout?.detail
    val host = TabHost(workspace, tabs, model.messages, model::refreshJob)
    Box(Modifier.fillMaxSize().testTag("jobs")) {
        if (list != null && detail != null) {
            TwoPane(state, model, list, detail, PaneContent(listState, host, onNewJob))
        } else {
            SinglePane(state, model, PaneContent(listState, host, onNewJob))
        }
        SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter))
    }
    JobSheets(state, model)
    JobCustomerSheet(model.customer, workspace.workshop.name)
}

private class PaneContent(
    val listState: LazyListState,
    val host: TabHost,
    val onNewJob: () -> Unit,
)

@Composable
private fun SinglePane(
    state: JobsState,
    model: JobsModel,
    content: PaneContent,
) {
    val detail = state.detail
    if (detail == null) {
        JobBookPane(state, content.listState, bookActions(model, content.onNewJob))
        return
    }
    BackHandler { if (detail.edit != null) model.cancelEdit() else model.closeJob() }
    JobDetailPane(state, detail, content.host, detailActions(model, twoPane = false), Modifier.fillMaxSize())
}

@Composable
private fun TwoPane(
    state: JobsState,
    model: JobsModel,
    list: DpRect,
    detailRect: DpRect,
    content: PaneContent,
) {
    val detail = state.detail
    BackHandler(enabled = detail != null) { if (detail?.edit != null) model.cancelEdit() else model.closeJob() }
    Row(Modifier.fillMaxSize()) {
        Box(Modifier.width(list.width).fillMaxHeight()) {
            JobBookPane(state, content.listState, bookActions(model, content.onNewJob))
        }
        val hinge = detailRect.left - list.right
        if (hinge > Scale.none) {
            Spacer(Modifier.width(hinge))
        } else {
            VerticalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        }
        Box(Modifier.weight(1f).fillMaxHeight()) {
            if (detail == null) {
                EmptyState(title = stringResource(R.string.jobs_pick_job_title), body = stringResource(R.string.jobs_pick_job_body))
            } else {
                JobDetailPane(state, detail, content.host, detailActions(model, twoPane = true), Modifier.fillMaxSize())
            }
        }
    }
}

@Composable
private fun NoticeEffect(
    notice: Notice?,
    snackbar: SnackbarHostState,
    shown: (Long) -> Unit,
) {
    val message = notice?.let { stringResource(it.message) }
    LaunchedEffect(notice?.id) {
        if (notice == null || message == null) return@LaunchedEffect
        snackbar.showSnackbar(message)
        shown(notice.id)
    }
}

@Composable
private fun bookActions(
    model: JobsModel,
    onNewJob: () -> Unit,
): BookActions =
    remember(model, onNewJob) {
        object : BookActions {
            override fun search(text: String) = model.search(text)

            override fun setFilter(filter: StatusFilter) = model.setFilter(filter)

            override fun toggleMine() = model.toggleMine()

            override fun clearFilters() = model.clearFilters()

            override fun refresh() = model.refresh()

            override fun select(jobId: String) = model.select(jobId)

            override fun newJob() = onNewJob()
        }
    }

@Composable
private fun detailActions(
    model: JobsModel,
    twoPane: Boolean,
): DetailActions =
    remember(model, twoPane) {
        object : DetailActions {
            override val back: (() -> Unit)? = if (twoPane) null else model::closeJob
            override val intake = IntakeActions(model::startEdit, model::editIntake, model::cancelEdit, model::saveIntake)

            override val customerLoading get() = model.customer.loading

            override fun editCustomer() = model.editCustomer()

            override fun retry() = model.refreshJob()

            override fun move(target: JobWorkStatus) = model.moveStatus(target)

            override fun openSheet(sheet: Sheet) = model.openSheet(sheet)

            override fun selectTab(tab: JobTab) = model.selectTab(tab)

            override fun retryHistory() = model.retryHistory()
        }
    }

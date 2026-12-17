package com.sankrav.garage.features.jobs

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.PrimaryScrollableTabRow
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.theme.Scale
import kotlinx.coroutines.flow.drop

/** The supplied tabs and what they need from the jobs feature. */
internal class TabHost(
    val workspace: Workspace,
    val slots: List<JobTabSlot>,
    val refreshJob: () -> Unit,
)

/**
 * The job's sections as swipeable pages under a scrollable tab row. Only tabs that exist are shown. The selected tab
 * lives in the model, so folding or rotating keeps it.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun JobTabs(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    host: TabHost,
    actions: DetailActions,
) {
    val visible = remember(host.slots) { visibleTabs(host.slots) }
    val index = visible.indexOf(detail.tab).coerceAtLeast(0)
    val pager = key(job.id) { rememberPagerState(initialPage = index) { visible.size } }
    val select by rememberUpdatedState<(JobTab) -> Unit>(actions::selectTab)
    LaunchedEffect(pager, index) { if (pager.currentPage != index) pager.animateScrollToPage(index) }
    LaunchedEffect(pager, visible) {
        // A restored pager can contain an older page than the model (for example after guided intake).
        snapshotFlow { pager.settledPage }.drop(1).collect { page ->
            if (page == pager.targetPage) visible.getOrNull(page)?.let(select)
        }
    }
    val sections = stringResource(R.string.jobs_detail_tabs_label)
    Column(Modifier.fillMaxSize()) {
        PrimaryScrollableTabRow(
            selectedTabIndex = index,
            modifier = Modifier.fillMaxWidth().semantics { contentDescription = sections },
            edgePadding = Scale.gap,
        ) {
            visible.forEachIndexed { position, tab ->
                Tab(
                    selected = position == index,
                    onClick = { select(tab) },
                    modifier = Modifier.testTag("tab-" + tab.name),
                    text = { Text(tabLabel(tab, host.slots)) },
                )
            }
        }
        HorizontalPager(state = pager, modifier = Modifier.weight(1f).fillMaxWidth(), key = { visible[it] }) { page ->
            when (val tab = visible[page]) {
                JobTab.Intake -> IntakeTab(state, detail, job, actions.intake)
                JobTab.History -> HistoryTab(detail.history, job, actions::retryHistory)
                else -> if (tab == detail.tab) SuppliedTab(host, tab, job)
            }
        }
    }
}

@Composable
private fun SuppliedTab(
    host: TabHost,
    tab: JobTab,
    job: JobDetailDto,
) {
    val slot = host.slots.firstOrNull { it.tab == tab } ?: return
    Box(Modifier.fillMaxSize()) {
        slot.content(JobTabScope(host.workspace, job, host.refreshJob))
    }
}

@Composable
private fun tabLabel(
    tab: JobTab,
    slots: List<JobTabSlot>,
): String =
    when (tab) {
        JobTab.Intake -> stringResource(R.string.jobs_detail_tabs_intake)
        JobTab.Photos -> photosLabel(slots.firstOrNull { it.tab == JobTab.Photos }?.badge ?: 0)
        JobTab.Work -> stringResource(R.string.jobs_detail_tabs_work)
        JobTab.Documents -> stringResource(R.string.jobs_detail_tabs_documents)
        JobTab.Notes -> stringResource(R.string.jobs_detail_tabs_notes)
        JobTab.History -> stringResource(R.string.jobs_detail_tabs_history)
    }

@Composable
private fun photosLabel(waiting: Int): String =
    if (waiting > 0) {
        stringResource(R.string.jobs_detail_tabs_photos_waiting, waiting.toString())
    } else {
        stringResource(R.string.jobs_detail_tabs_photos)
    }

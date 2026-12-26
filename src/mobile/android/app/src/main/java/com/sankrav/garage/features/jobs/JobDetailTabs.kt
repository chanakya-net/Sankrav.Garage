package com.sankrav.garage.features.jobs

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.PrimaryScrollableTabRow
import androidx.compose.material3.Tab
import androidx.compose.material3.TabRowDefaults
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
import androidx.compose.ui.unit.Dp
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.theme.Scale
import kotlinx.coroutines.flow.drop

/** The supplied tabs and what they need from the jobs feature. */
internal class TabHost(
    val workspace: Workspace,
    val slots: List<JobTabSlot>,
    val messages: JobMessages,
    val refreshJob: () -> Unit,
)

/**
 * All job sections as direct swipeable tabs under a smooth scrollable tab row (no hidden "More" modal trap).
 * The selected tab lives in the model, so folding or rotating keeps it.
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
    val visible =
        remember(host.slots) {
            val available = visibleTabs(host.slots)
            listOf(JobTab.Intake, JobTab.Photos, JobTab.Work, JobTab.Documents, JobTab.Notes, JobTab.History).filter { it in available }
        }
    val hasDocuments = JobTab.Documents in visible
    val index = visible.indexOf(detail.tab).coerceAtLeast(0)
    val pager = key(job.id) { rememberPagerState(initialPage = index) { visible.size } }
    val select by rememberUpdatedState<(JobTab) -> Unit>(actions::selectTab)
    LaunchedEffect(pager, index) { if (pager.currentPage != index) pager.animateScrollToPage(index) }
    LaunchedEffect(pager, visible) {
        snapshotFlow { pager.settledPage }.drop(1).collect { page ->
            if (page == pager.targetPage) visible.getOrNull(page)?.let(select)
        }
    }
    Column(Modifier.fillMaxSize()) {
        SectionTabs(visible, index, host.slots, actions::selectTab)
        HorizontalPager(state = pager, modifier = Modifier.weight(1f).fillMaxWidth(), key = { visible[it] }) { page ->
            when (val tab = visible[page]) {
                JobTab.Intake -> {
                    IntakeTab(
                        state = state,
                        detail = detail,
                        job = job,
                        actions = actions.intake,
                        onDocuments = { actions.selectTab(JobTab.Documents) }.takeIf { hasDocuments },
                    ) { JobMessagesSection(host.messages, host.workspace, job) }
                }

                JobTab.History -> {
                    HistoryTab(detail.history, job, actions::retryHistory)
                }

                else -> {
                    if (tab == detail.tab) SuppliedTab(host, tab, job)
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SectionTabs(
    visible: List<JobTab>,
    index: Int,
    slots: List<JobTabSlot>,
    select: (JobTab) -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val sections = stringResource(R.string.jobs_detail_tabs_label)
    val labels = visible.associateWith { tabLabel(it, slots) }
    PrimaryScrollableTabRow(
        selectedTabIndex = index,
        modifier = Modifier.fillMaxWidth().semantics { contentDescription = sections },
        containerColor = scheme.surfaceContainerLowest,
        contentColor = scheme.primary,
        edgePadding = Scale.field,
        minTabWidth = Scale.target,
        indicator = {
            TabRowDefaults.PrimaryIndicator(
                modifier = Modifier.tabIndicatorOffset(index, matchContentSize = true),
                width = Dp.Unspecified,
                color = scheme.primary,
            )
        },
        divider = { HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant) },
    ) {
        visible.forEach { tab ->
            val selected = visible[index] == tab
            Tab(
                selected = selected,
                onClick = { select(tab) },
                modifier = Modifier.testTag("tab-" + tab.name),
                selectedContentColor = scheme.primary,
                unselectedContentColor = scheme.onSurfaceVariant,
            ) {
                Text(
                    labels.getValue(tab),
                    Modifier.padding(vertical = Scale.cardPad, horizontal = Scale.sm),
                    style = MaterialTheme.typography.labelLarge,
                    maxLines = 1,
                )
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

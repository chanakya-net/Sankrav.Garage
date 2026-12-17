package com.sankrav.garage.features.jobs

import androidx.compose.runtime.Composable
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace

/** What a supplied tab gets: the active workspace, the job as last loaded, and a way to reload it after a change. */
internal data class JobTabScope(
    val workspace: Workspace,
    val job: JobDetailDto,
    val refreshJob: () -> Unit,
)

/**
 * A Job Detail tab supplied by the root (Photos, Work, Documents or Notes), so jobs never imports those features.
 * [badge] above zero shows on the Photos tab as the count still waiting to upload. Content fills a page of bounded
 * height and scrolls itself (LazyColumn with stable keys for lists); scrolling it first moves the job header away.
 */
internal class JobTabSlot(
    val tab: JobTab,
    val badge: Int = 0,
    val content: @Composable (JobTabScope) -> Unit,
) {
    init {
        require(tab != JobTab.Intake && tab != JobTab.History) { "Intake and History belong to jobs" }
    }
}

/** Intake first and History last, with each supplied tab in its fixed place between them. */
internal fun visibleTabs(slots: List<JobTabSlot>): List<JobTab> =
    listOf(JobTab.Intake) + slots.map { it.tab }.distinct().sorted() + JobTab.History

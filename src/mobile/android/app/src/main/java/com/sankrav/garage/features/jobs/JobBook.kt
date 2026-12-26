package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobBookDto
import com.sankrav.garage.core.api.JobSummaryDto
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

/** Everything the Job Book can ask for. */
internal interface BookActions {
    fun search(text: String)

    fun openFilter()

    fun toggleMine()

    fun clearFilters()

    fun refresh()

    fun select(jobId: String)

    fun newJob()
}

/**
 * Screen 7. Dedicated pill search, horizontal floor filter strip, HSRP job cards, and thumb-zone Extended FAB.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun JobBookPane(
    state: JobsState,
    listState: LazyListState,
    actions: BookActions,
    modifier: Modifier = Modifier,
) {
    val title = stringResource(R.string.jobs_title)
    val scheme = MaterialTheme.colorScheme
    Box(modifier.fillMaxSize().background(scheme.background).semantics { paneTitle = title }) {
        Column(Modifier.fillMaxSize()) {
            BookControls(state, actions)
            PullToRefreshBox(
                isRefreshing = state.book.refreshing,
                onRefresh = actions::refresh,
                modifier = Modifier.weight(1f).fillMaxWidth(),
            ) {
                LazyColumn(
                    state = listState,
                    modifier = Modifier.fillMaxSize().testTag("job-list"),
                    contentPadding =
                        PaddingValues(
                            start = Scale.gap,
                            end = Scale.gap,
                            top = Scale.field,
                            bottom = if (state.desk) Scale.fabPadding else Scale.section,
                        ),
                    verticalArrangement = Arrangement.spacedBy(Scale.field),
                ) {
                    bookContent(state, actions)
                }
            }
        }
        if (state.desk) {
            ExtendedFloatingActionButton(
                onClick = actions::newJob,
                modifier = Modifier.align(Alignment.BottomEnd).padding(Scale.gap).testTag("new-job"),
                shape = Scale.tile,
                containerColor = scheme.primary,
                contentColor = scheme.onPrimary,
            ) {
                Icon(painterResource(R.drawable.ic_add), contentDescription = null)
                Text(
                    stringResource(R.string.jobs_new_job),
                    modifier = Modifier.padding(start = Scale.sm),
                    style = MaterialTheme.typography.labelLarge,
                )
            }
        }
    }
}

@Composable
private fun BookControls(
    state: JobsState,
    actions: BookActions,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), color = scheme.surfaceContainerLowest) {
        Column(
            Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.field),
            verticalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            SearchField(state.book.search, actions::search)
            FilterStrip(state, actions)
            if (state.mechanic) {
                Surface(Modifier.fillMaxWidth(), shape = Scale.corner, color = scheme.primaryContainer) {
                    Text(
                        stringResource(R.string.jobs_mine_only_notice),
                        Modifier.padding(horizontal = Scale.field, vertical = Scale.sm),
                        style = MaterialTheme.typography.bodySmall,
                        color = scheme.onPrimaryContainer,
                    )
                }
            }
        }
    }
    HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
}

@Composable
private fun SearchField(
    value: String,
    onChange: (String) -> Unit,
) {
    val fill = MaterialTheme.colorScheme.surfaceContainerLow
    val hint = stringResource(R.string.jobs_search_placeholder)
    val focus = LocalFocusManager.current
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        modifier = Modifier.fillMaxWidth().semantics { contentDescription = hint }.testTag("job-search"),
        placeholder = { Text(hint, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        colors =
            OutlinedTextFieldDefaults.colors(
                unfocusedContainerColor = fill,
                focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerLowest,
                unfocusedBorderColor = fill,
            ),
        leadingIcon = {
            Icon(painterResource(R.drawable.ic_search), contentDescription = stringResource(R.string.jobs_search_label))
        },
        trailingIcon = {
            if (value.isNotEmpty()) {
                IconButton(onClick = { onChange("") }) {
                    Icon(painterResource(R.drawable.ic_close), contentDescription = stringResource(R.string.search_clear))
                }
            }
        },
        singleLine = true,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { focus.clearFocus() }),
        shape = Scale.pill,
    )
}

@Composable
private fun FilterStrip(
    state: JobsState,
    actions: BookActions,
) {
    val scheme = MaterialTheme.colorScheme
    val activeChipColors =
        FilterChipDefaults.filterChipColors(
            selectedContainerColor = scheme.primary,
            selectedLabelColor = scheme.onPrimary,
            selectedLeadingIconColor = scheme.onPrimary,
            selectedTrailingIconColor = scheme.onPrimary,
        )
    Row(
        modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        FilterChip(
            selected = state.book.filter != StatusFilter.All,
            onClick = actions::openFilter,
            label = { Text(filterLabel(state.book.filter), maxLines = 1, overflow = TextOverflow.Ellipsis) },
            trailingIcon = { Icon(painterResource(R.drawable.ic_arrow_drop_down), null, Modifier.size(Scale.icon)) },
            modifier = Modifier.testTag("status-filter"),
            shape = Scale.pill,
            colors = activeChipColors,
        )
        if (!state.mechanic) {
            FilterChip(
                selected = state.book.mine,
                onClick = actions::toggleMine,
                label = { Text(stringResource(R.string.jobs_assigned_to_me), maxLines = 1) },
                leadingIcon = {
                    Icon(
                        painterResource(if (state.book.mine) R.drawable.ic_check else R.drawable.ic_person),
                        contentDescription = null,
                        modifier = Modifier.size(Scale.iconSm),
                    )
                },
                modifier = Modifier.testTag("mine-filter"),
                shape = Scale.pill,
            )
        }
    }
}

@Composable
internal fun filterLabel(filter: StatusFilter): String =
    when (filter) {
        StatusFilter.Active -> stringResource(R.string.jobs_filter_active)
        StatusFilter.All -> stringResource(R.string.jobs_filter_all)
        is StatusFilter.Only -> stringResource(statusLabel(filter.status))
    }

private fun LazyListScope.bookContent(
    state: JobsState,
    actions: BookActions,
) {
    val book = state.book.book
    val problem = state.book.problem
    when {
        book == null && problem != null -> {
            item(key = "error") {
                ErrorState(
                    title = stringResource(problem.message),
                    retryLabel = stringResource(R.string.app_retry),
                    onRetry = actions::refresh,
                )
            }
        }

        book == null -> {
            item(key = "loading") { ListSkeleton(stringResource(R.string.app_loading)) }
        }

        else -> {
            notices(state, book, actions)
            if (book.jobs.isEmpty()) item(key = "empty") { EmptyBook(state, actions) } else rows(state, book, actions)
        }
    }
}

private fun LazyListScope.notices(
    state: JobsState,
    book: JobBookDto,
    actions: BookActions,
) {
    if (state.book.problem != null) {
        item(key = "stale") {
            val wait = secondsUntil(state.book.retryAt)
            NoticeBanner(
                message =
                    if (wait > 0L) {
                        stringResource(R.string.error_retry_after_seconds, wait.toString())
                    } else {
                        stringResource(R.string.jobs_refresh_failed)
                    },
                tone = Tone.Warning,
                modifier = Modifier.testTag("book-stale"),
                actionLabel = stringResource(R.string.app_retry).takeIf { wait == 0L },
                onAction = actions::refresh,
            )
        }
    }
    if (book.atCap) {
        item(key = "cap") {
            NoticeBanner(
                message = stringResource(R.string.jobs_result_limit_hint, JobBookDto.JOB_BOOK_CAP.toString()),
                tone = Tone.Info,
                modifier = Modifier.testTag("cap-hint"),
            )
        }
    }
}

private fun LazyListScope.rows(
    state: JobsState,
    book: JobBookDto,
    actions: BookActions,
) {
    val now = Instant.now()
    val groups = book.jobs.groupBy { deadlineSection(it, book.timeZone, now) }
    DeadlineSection.entries.forEach { section ->
        val jobs = groups[section]?.sortedBy { it.expectedHandover } ?: return@forEach
        item(key = section.name) { SectionTitle(section, jobs.size) }
        items(jobs, key = { it.id }, contentType = { "job" }) { job -> BookRow(job, book, state, actions, now) }
    }
}

@Composable
private fun SectionTitle(
    section: DeadlineSection,
    count: Int,
) {
    val color = if (section == DeadlineSection.Overdue) toneColors(Tone.Danger).content else MaterialTheme.colorScheme.onSurfaceVariant
    Row(
        Modifier.fillMaxWidth().padding(top = Scale.xs, start = Scale.xs, end = Scale.xs).semantics { heading() },
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(stringResource(section.label), style = MaterialTheme.typography.titleSmall, color = color)
        Text(count.toString(), style = NumberType.small, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun BookRow(
    job: JobSummaryDto,
    book: JobBookDto,
    state: JobsState,
    actions: BookActions,
    now: Instant,
) {
    val locale = currentLocale()
    val facts =
        remember(job, book.timeZone, state.seesAgeing, locale, now) {
            rowFacts(job, book.timeZone, state.seesAgeing, now, locale)
        }
    JobRow(
        job = job,
        facts = facts,
        selected = job.id == state.selectedId,
        onClick = { actions.select(job.id) },
        modifier = Modifier.testTag("job-" + job.id),
    )
}

/** Three different truths: nothing matches the filters, nothing is assigned to you, or the workshop has no jobs. */
@Composable
private fun EmptyBook(
    state: JobsState,
    actions: BookActions,
) {
    val book = state.book
    val onlyMine = book.mine && book.search.isBlank() && book.filter == StatusFilter.Active
    when {
        onlyMine -> {
            EmptyState(
                title = stringResource(R.string.jobs_empty_assigned_title),
                body = stringResource(R.string.jobs_empty_assigned_body),
                actionLabel = stringResource(R.string.jobs_show_all),
                onAction = actions::toggleMine,
            )
        }

        book.filtered -> {
            EmptyState(
                title = stringResource(R.string.jobs_empty_filtered_title),
                body = stringResource(R.string.jobs_empty_filtered_body),
                actionLabel = stringResource(R.string.jobs_clear_filters),
                onAction = actions::clearFilters,
            )
        }

        state.mechanic -> {
            EmptyState(title = stringResource(R.string.jobs_empty_assigned_title), body = stringResource(R.string.jobs_empty_assigned_body))
        }

        else -> {
            EmptyState(title = stringResource(R.string.jobs_empty_title), body = stringResource(R.string.jobs_empty_body))
        }
    }
}

package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconToggleButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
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
 * Screen 7. Search, filters and the live list of jobs, with a pull to refresh. A failed refresh keeps the last list
 * on screen with a notice; a failed first load says so instead of pretending the workshop is empty.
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
    Box(modifier.fillMaxSize().semantics { paneTitle = title }) {
        Column(Modifier.fillMaxSize()) {
            SearchField(state, actions)
            if (state.mechanic) {
                Text(
                    stringResource(R.string.jobs_mine_only_notice),
                    Modifier.padding(horizontal = Scale.gap),
                    style = MaterialTheme.typography.bodySmall,
                )
            }
            PullToRefreshBox(
                isRefreshing = state.book.refreshing,
                onRefresh = actions::refresh,
                modifier = Modifier.weight(1f).fillMaxWidth(),
            ) {
                LazyColumn(
                    state = listState,
                    modifier = Modifier.fillMaxSize().testTag("job-list"),
                    contentPadding = PaddingValues(bottom = Scale.gap),
                ) {
                    bookContent(state, actions)
                }
            }
            if (state.desk) {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                Button(
                    onClick = actions::newJob,
                    modifier =
                        Modifier
                            .align(Alignment.End)
                            .padding(horizontal = Scale.gap, vertical = Scale.sm)
                            .widthIn(max = Scale.form)
                            .fillMaxWidth()
                            .heightIn(min = Scale.target)
                            .testTag("new-job"),
                    shape = Scale.tile,
                ) {
                    Icon(painterResource(R.drawable.ic_add), contentDescription = null)
                    Text(stringResource(R.string.jobs_new_job), Modifier.padding(start = Scale.sm))
                }
            }
        }
    }
}

@Composable
private fun SearchField(
    state: JobsState,
    actions: BookActions,
) {
    val value = state.book.search
    val onChange = actions::search
    val fill = MaterialTheme.colorScheme.surfaceContainer
    val hint = stringResource(R.string.jobs_search_placeholder)
    val focus = LocalFocusManager.current
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        modifier =
            Modifier
                .fillMaxWidth()
                .padding(
                    start = Scale.gap,
                    end = Scale.gap,
                    top = Scale.sm,
                    bottom = Scale.sm,
                ).semantics { contentDescription = hint }
                .testTag("job-search"),
        placeholder = { Text(stringResource(R.string.jobs_search_label)) },
        colors =
            OutlinedTextFieldDefaults.colors(
                unfocusedContainerColor = fill,
                focusedContainerColor = fill,
                unfocusedBorderColor = fill,
            ),
        leadingIcon = { Icon(painterResource(R.drawable.ic_search), contentDescription = null) },
        trailingIcon = {
            if (value.isEmpty()) {
                FilterRow(state, actions)
            } else {
                IconButton(onClick = { onChange("") }) {
                    Icon(painterResource(R.drawable.ic_close), contentDescription = stringResource(R.string.search_clear))
                }
            }
        },
        singleLine = true,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { focus.clearFocus() }),
        shape = Scale.tile,
    )
}

@Composable
private fun FilterRow(
    state: JobsState,
    actions: BookActions,
) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        TextButton(onClick = actions::openFilter, modifier = Modifier.testTag("status-filter").widthIn(max = Scale.hero + Scale.section)) {
            Text(filterLabel(state.book.filter), maxLines = 2, overflow = TextOverflow.Ellipsis)
            Icon(painterResource(R.drawable.ic_arrow_drop_down), null)
        }
        if (!state.mechanic) {
            IconToggleButton(
                checked = state.book.mine,
                onCheckedChange = { actions.toggleMine() },
                modifier = Modifier.testTag("mine-filter"),
            ) {
                Icon(
                    painterResource(if (state.book.mine) R.drawable.ic_check else R.drawable.ic_group),
                    stringResource(R.string.jobs_assigned_to_me),
                )
            }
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
            // Rate limited: say how long the list waits (searches and refreshes are held until then), not "try again".
            val wait = secondsUntil(state.book.retryAt)
            NoticeBanner(
                message =
                    if (wait > 0L) {
                        stringResource(R.string.error_retry_after_seconds, wait.toString())
                    } else {
                        stringResource(R.string.jobs_refresh_failed)
                    },
                tone = Tone.Warning,
                modifier = Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs).testTag("book-stale"),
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
                modifier = Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs).testTag("cap-hint"),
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
        item(key = section.name) {
            Text(
                stringResource(R.string.ui_count, stringResource(section.label), jobs.size.toString()),
                Modifier
                    .fillMaxWidth()
                    .background(MaterialTheme.colorScheme.surfaceContainer)
                    .padding(horizontal = Scale.gap, vertical = Scale.sm)
                    .semantics { heading() },
                style = MaterialTheme.typography.labelLarge,
            )
        }
        itemsIndexed(jobs, key = { _, job -> job.id }, contentType = { _, _ -> "job" }) { index, job ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            BookRow(job, book, state, actions, now)
        }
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

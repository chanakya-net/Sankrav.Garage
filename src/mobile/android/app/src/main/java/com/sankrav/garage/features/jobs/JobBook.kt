package com.sankrav.garage.features.jobs

import android.view.accessibility.AccessibilityManager
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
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

    fun setFilter(filter: StatusFilter)

    fun toggleMine()

    fun clearFilters()

    fun refresh()

    fun select(jobId: String)

    fun newJob()
}

/**
 * The overview scrolls away so the job list remains usable on short screens.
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
        PullToRefreshBox(
            isRefreshing = state.book.refreshing,
            onRefresh = actions::refresh,
            modifier = Modifier.fillMaxSize(),
        ) {
            LazyColumn(
                state = listState,
                modifier = Modifier.fillMaxSize().testTag("job-list"),
                contentPadding =
                    PaddingValues(
                        start = Scale.gap,
                        end = Scale.gap,
                        top = Scale.xs,
                        bottom = if (state.desk) Scale.fabPadding else Scale.section,
                    ),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
            ) {
                item(key = "overview") {
                    val book = state.book.book
                    val overview = state.book.overview
                    if (book != null && overview != null) {
                        WorkshopOverview(book.timeZone, overview, state.mechanic, state.book.filter, actions::setFilter)
                    }
                }
                stickyHeader(key = "search") { SearchControls(state, actions) }
                item(key = "filters") { BookControls(state, actions) }
                bookContent(state, actions)
            }
        }
        if (state.desk) {
            NewJobButton(listState, actions::newJob, Modifier.align(Alignment.BottomEnd).padding(Scale.field))
        }
    }
}

@Composable
private fun NewJobButton(
    listState: LazyListState,
    onClick: () -> Unit,
    modifier: Modifier,
) {
    val accessibility = LocalContext.current.getSystemService(AccessibilityManager::class.java)
    val expanded by remember(listState) { derivedStateOf { !listState.canScrollBackward } }
    val label = stringResource(R.string.jobs_new_job)
    val scheme = MaterialTheme.colorScheme
    AnimatedVisibility(
        visible = !listState.isScrollInProgress || accessibility?.isTouchExplorationEnabled == true,
        modifier = modifier,
        enter = fadeIn(),
        exit = fadeOut(),
    ) {
        ExtendedFloatingActionButton(
            text = { Text(label, style = MaterialTheme.typography.labelLarge) },
            icon = { Icon(painterResource(R.drawable.ic_add), if (expanded) null else label) },
            expanded = expanded,
            onClick = onClick,
            modifier = Modifier.testTag("new-job"),
            shape = Scale.pill,
            containerColor = scheme.primary,
            contentColor = scheme.onPrimary,
        )
    }
}

@Composable
private fun SearchControls(
    state: JobsState,
    actions: BookActions,
) {
    val scheme = MaterialTheme.colorScheme
    val line = MaterialTheme.typography.bodySmall.lineHeight
    val height = with(LocalDensity.current) { (line.toDp() + Scale.gap * 2).coerceAtLeast(Scale.target) }
    Row(
        Modifier.fillMaxWidth().background(scheme.background),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        SearchField(state.book.search, actions::search, Modifier.weight(1f).height(height))
        if (!state.mechanic) {
            val mine = state.book.mine
            Surface(
                checked = mine,
                onCheckedChange = { actions.toggleMine() },
                modifier = Modifier.testTag("mine-filter"),
                shape = Scale.corner,
                color = if (mine) scheme.primary else scheme.surfaceContainerLowest,
                contentColor = if (mine) scheme.onPrimary else scheme.primary,
                border = if (mine) null else BorderStroke(Scale.stroke, scheme.outlineVariant),
            ) {
                Column(
                    Modifier.widthIn(min = Scale.target + Scale.gap).heightIn(min = height).padding(horizontal = Scale.sm),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                ) {
                    Icon(
                        painterResource(if (mine) R.drawable.ic_person else R.drawable.ic_group),
                        null,
                        Modifier.size(Scale.icon),
                    )
                    val label = stringResource(if (mine) R.string.jobs_mine else R.string.jobs_filter_all)
                    Text(label, style = MaterialTheme.typography.labelSmall)
                }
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
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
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

@Composable
private fun SearchField(
    value: String,
    onChange: (String) -> Unit,
    modifier: Modifier,
) {
    val fill = MaterialTheme.colorScheme.surfaceContainerLowest
    val hint = stringResource(R.string.jobs_search_placeholder)
    val focus = LocalFocusManager.current
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        modifier = modifier.semantics { contentDescription = hint }.testTag("job-search"),
        textStyle = MaterialTheme.typography.bodySmall,
        placeholder = { Text(stringResource(R.string.dashboard_search), style = MaterialTheme.typography.bodySmall, maxLines = 1) },
        colors =
            OutlinedTextFieldDefaults.colors(
                unfocusedContainerColor = fill,
                focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerLowest,
                unfocusedBorderColor = MaterialTheme.colorScheme.outlineVariant,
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
        shape = Scale.corner,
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
            containerColor = scheme.surfaceContainerLowest,
            selectedContainerColor = scheme.primary,
            selectedLabelColor = scheme.onPrimary,
            selectedLeadingIconColor = scheme.onPrimary,
            selectedTrailingIconColor = scheme.onPrimary,
        )
    val selected = state.book.filter
    val options = StatusFilter.choices
    val label = stringResource(R.string.jobs_status_filter_label)
    val scroll = rememberLazyListState()
    LaunchedEffect(selected) {
        val index = options.indexOf(selected)
        val layout = scroll.layoutInfo
        val visible = layout.visibleItemsInfo.any { it.index == index && it.offset >= 0 && it.offset + it.size <= layout.viewportEndOffset }
        if (!visible) scroll.scrollToItem(index)
    }
    LazyRow(
        modifier =
            Modifier
                .fillMaxWidth()
                .testTag("status-filter")
                .semantics { contentDescription = label },
        state = scroll,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        items(options) { filter ->
            FilterChip(
                selected = state.book.filter == filter,
                onClick = { if (filter != state.book.filter) actions.setFilter(filter) },
                label = { Text(filterLabel(filter), style = MaterialTheme.typography.labelMedium, maxLines = 1) },
                shape = Scale.pill,
                colors = activeChipColors,
                border = null,
            )
        }
    }
}

@Composable
internal fun filterLabel(filter: StatusFilter): String =
    when (filter) {
        StatusFilter.WaitingParts -> stringResource(R.string.jobs_delay_waiting_for_parts)
        StatusFilter.Active -> stringResource(R.string.jobs_filter_active)
        StatusFilter.All -> stringResource(R.string.jobs_filter_all)
        is StatusFilter.Only -> stringResource(statusLabel(filter.status))
    }

private fun LazyListScope.bookContent(
    state: JobsState,
    actions: BookActions,
) {
    val book = state.book.matchingBook
    when {
        book == null -> {
            item(key = "pending") { PendingBook(state.book, actions) }
        }

        else -> {
            notices(state, book, actions)
            val visible = state.book.visibleJobs(book)
            if (visible.jobs.isEmpty()) item(key = "empty") { EmptyBook(state, actions) } else rows(state, visible, actions)
        }
    }
}

@Composable
private fun PendingBook(
    state: BookState,
    actions: BookActions,
) {
    val wait = secondsUntil(state.retryAt)
    val problem = state.problem
    when {
        wait > 0L -> {
            NoticeBanner(
                message = stringResource(R.string.error_retry_after_seconds, wait.toString()),
                tone = Tone.Warning,
            )
        }

        state.loading || problem == null -> {
            ListSkeleton(stringResource(R.string.app_loading))
        }

        else -> {
            ErrorState(
                title = stringResource(problem.message),
                retryLabel = stringResource(R.string.app_retry),
                onRetry = actions::refresh,
            )
        }
    }
}

private fun LazyListScope.notices(
    state: JobsState,
    book: JobBookDto,
    actions: BookActions,
) {
    if (state.book.problem != null || state.book.retryAt != null) {
        item(key = "stale") {
            val wait = secondsUntil(state.book.retryAt)
            if (wait == 0L && state.book.problem == null) return@item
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

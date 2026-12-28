package com.sankrav.garage.features.work

import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.favourites.FavouritesEditor
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

@Composable
internal fun WorkTab(
    model: WorkModel,
    workspace: Workspace,
    job: JobDetailDto,
    host: WorkHost,
) {
    LaunchedEffect(workspace.epoch, job.id, job.revision) {
        model.bind(workspace, job, host)
    }
    // A customer can answer while the app is backgrounded without any local edit to this job.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        if (model.matches(workspace, job)) model.resume()
    }
    val state = model.state
    if (!model.matches(workspace, job)) {
        ListSkeleton(stringResource(R.string.app_loading))
        return
    }
    if (state.rules?.desk == true) FavouritesEditor(model.favourites)
    CompositionLocalProvider(LocalBusy provides (LocalBusy.current || state.busy)) {
        val rules = state.rules
        if (rules == null && state.busy) {
            ListSkeleton(stringResource(R.string.app_loading))
        } else {
            WorkContent(model, state, rules)
            if (rules != null) WorkSheets(model, state, rules)
        }
    }
}

@Composable
private fun WorkContent(
    model: WorkModel,
    state: WorkState,
    rules: WorkRules?,
) {
    val list = rememberLazyListState()
    LaunchedEffect(state.error, state.review, state.pending, state.draft) {
        if (state.draft == null && (state.error != null || state.review || state.pending.isNotEmpty())) list.scrollToItem(0)
    }
    Column(Modifier.fillMaxSize().testTag("job-work")) {
        if (state.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
        LazyColumn(
            state = list,
            contentPadding = PaddingValues(Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            item("top") {
                WorkNotice(model, state)
                if (!state.stale && rules == null) WorkLink(R.string.work_refresh, enabled = !state.cooling, onClick = model::reload)
            }
            if (rules == null) return@LazyColumn
            items(state.pending, key = { it.id }) { PendingCard(it, rules, model) }
            item("summary") { WorkSummary(model, state, rules) }
            items(rules.work.lines, key = { it.id }) { line -> WorkLine(line, rules, model) }
            item("estimates") { Estimates(rules, model) }
            if (rules.requests.isNotEmpty()) item("requests") { SectionHeader(stringResource(R.string.work_requests_title)) }
            items(rules.requests, key = { it.id }) { ApprovalRequest(it, rules, model) }
            items(rules.work.approvals, key = { it.id }) { RecordedAnswer(it, rules) }
            if (rules.desk) item("handover") { Handover(rules, model) }
        }
    }
}

@Composable
private fun WorkSummary(
    model: WorkModel,
    state: WorkState,
    rules: WorkRules,
) {
    var show by rememberSaveable { mutableStateOf(false) }
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
        if (rules.seePrices && rules.work.lines.isEmpty()) {
            TextButton(onClick = { show = !show }, modifier = Modifier.fillMaxWidth()) {
                Text(stringResource(R.string.ui_cost), Modifier.weight(1f))
                Icon(painterResource(if (show) R.drawable.ic_expand_more else R.drawable.ic_chevron_right), null)
            }
            if (show) WorkTotals(rules)
        } else {
            WorkTotals(rules)
        }
        if (rules.canEdit || rules.desk) WorkActionRow(model, state, rules)
        SectionHeader(
            text = stringResource(R.string.work_lines_title),
            trailing =
                if (!state.stale) {
                    { WorkLink(R.string.work_refresh, enabled = !state.cooling, onClick = model::reload) }
                } else {
                    null
                },
        )
        if (rules.work.lines.isEmpty()) {
            Text(
                stringResource(R.string.work_no_lines),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun WorkActionRow(
    model: WorkModel,
    state: WorkState,
    rules: WorkRules,
) {
    val stacked = LocalDensity.current.fontScale > 1.3f
    if (stacked || !(rules.canEdit && rules.desk)) {
        Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            if (rules.canEdit) AddLineButton(state, model, Modifier.fillMaxWidth())
            if (rules.desk) FavouritesButton(model, Modifier.fillMaxWidth())
        }
    } else {
        Row(Modifier.fillMaxWidth().height(IntrinsicSize.Min), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            AddLineButton(state, model, Modifier.weight(1f).fillMaxHeight())
            FavouritesButton(model, Modifier.weight(1f).fillMaxHeight())
        }
    }
}

@Composable
private fun AddLineButton(
    state: WorkState,
    model: WorkModel,
    modifier: Modifier,
) {
    Button(
        onClick = { model.edit(ItemEditor()) },
        enabled = state.writeable && !LocalBusy.current,
        modifier = modifier.heightIn(min = Scale.control),
        shape = Scale.tile,
        contentPadding = PaddingValues(horizontal = Scale.sm, vertical = Scale.sm),
    ) {
        Icon(painterResource(R.drawable.ic_add), null, Modifier.size(Scale.icon))
        Text(
            stringResource(R.string.work_add_line),
            Modifier.padding(start = Scale.xs),
        )
    }
}

@Composable
private fun FavouritesButton(
    model: WorkModel,
    modifier: Modifier,
) {
    OutlinedButton(
        onClick = model.favourites::open,
        enabled = !LocalBusy.current,
        modifier = modifier.heightIn(min = Scale.control),
        shape = Scale.tile,
        contentPadding = PaddingValues(horizontal = Scale.sm, vertical = Scale.sm),
    ) {
        Icon(painterResource(R.drawable.ic_work_star), null, Modifier.size(Scale.icon))
        Text(stringResource(R.string.work_favourites_short), Modifier.padding(start = Scale.xs))
    }
}

@Composable
internal fun WorkNotice(
    model: WorkModel,
    state: WorkState,
) {
    state.notice?.let { NoticeBanner(stringResource(it), Tone.Success) }
    state.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
    retryCountdown(state.retryAt)
    if (state.stale && !state.busy) Action(R.string.app_retry, Style.Secondary, enabled = !state.cooling, onClick = model::reload)
    if (state.review && !state.stale && state.draft == null) {
        Action(R.string.work_review, Style.Secondary) { model.reviewed(false) }
    }
}

@Composable
private fun PendingCard(
    pending: PendingOperation,
    rules: WorkRules,
    model: WorkModel,
) {
    val label =
        when (pending.type) {
            CommandType.Estimate -> R.string.work_create_estimate
            CommandType.Completion -> R.string.work_complete_job
            CommandType.WorkEntry -> R.string.work_record_used
            CommandType.OpenJob, CommandType.IntakeReceipt -> return
        }
    WorkCard {
        val warning =
            when {
                !pending.readable -> R.string.work_unreadable
                pending.state != OperationState.Rejected -> R.string.work_unconfirmed
                pending.type == CommandType.WorkEntry -> R.string.error_work_entry_id_taken
                else -> R.string.error_document_request_key_reused
            }
        NoticeBanner(stringResource(warning), Tone.Warning)
        Text(stringResource(label))
        Text(stamp(pending.submittedAt, rules))
        rules.work.lines
            .find { it.id == pending.targetId?.substringAfter('/') }
            ?.let { Text(it.description) }
        if (pending.readable && pending.state != OperationState.Rejected && rules.mayRetry(pending.type)) {
            Action(R.string.app_retry, Style.Secondary, enabled = !model.state.stale && !model.state.cooling && !model.state.review) {
                model.retry(pending.id)
            }
        }
        WorkLink(R.string.work_forget, enabled = !model.state.cooling) { model.edit(ForgetDraft(pending.id)) }
    }
}

@Composable
internal fun WorkCard(
    danger: Boolean = false,
    content: @Composable ColumnScope.() -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, if (danger) scheme.error else scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth().padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.sm), content = content)
    }
}

@Composable
internal fun WorkLink(
    @StringRes text: Int,
    enabled: Boolean = true,
    onClick: () -> Unit,
) {
    TextButton(onClick = onClick, enabled = enabled && !LocalBusy.current) { Text(stringResource(text)) }
}

@Composable
internal fun WorkTotals(rules: WorkRules) {
    val work = rules.work
    val scheme = MaterialTheme.colorScheme
    if (!rules.seePrices) {
        NoticeBanner(stringResource(R.string.work_prices_hidden_banner), Tone.Info)
        ApprovalNotice(work.approvalState)
    } else {
        WorkCard {
            WorkTotalMetrics(work.plannedTotalPaise, work.approvedTotalPaise, work.actualTotalPaise)
            val planned = work.plannedTotalPaise ?: 0L
            val approved = work.approvedTotalPaise
            if (planned > 0L && approved != null) {
                LinearProgressIndicator(
                    progress = { (approved.toFloat() / planned).coerceIn(0f, 1f) },
                    // The adjacent totals already announce the exact planned and approved amounts.
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .height(Scale.progressHeight)
                            .clip(Scale.pill)
                            .clearAndSetSemantics {},
                    gapSize = Scale.none,
                    color = toneColors(Tone.Success).accent,
                    trackColor = scheme.surfaceContainerHigh,
                    drawStopIndicator = {},
                )
            }
            ApprovalNotice(work.approvalState)
        }
    }
}

@Composable
private fun ApprovalNotice(state: String?) {
    when (state) {
        "WaitingForApproval" -> NoticeBanner(stringResource(R.string.work_approval_state_waiting_for_approval), Tone.Warning)
        "CustomerDeclinedSome" -> NoticeBanner(stringResource(R.string.work_approval_state_customer_declined_some), Tone.Danger)
    }
}

@Composable
private fun WorkTotalMetrics(
    planned: Long?,
    approved: Long?,
    actual: Long?,
) {
    val measurer = rememberTextMeasurer()
    val density = LocalDensity.current
    val amounts = listOfNotNull(planned, approved, actual).map(MoneyMath::formatRupees)
    val labels = listOf(stringResource(R.string.work_planned), stringResource(R.string.work_approved), stringResource(R.string.work_actual))
    val labelStyle = MaterialTheme.typography.bodySmall
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val columnWidthPx = with(density) { ((maxWidth - Scale.divider * 2) / 3 - Scale.sm * 2).toPx() }
        val fitsRow =
            density.fontScale <= 1.3f &&
                labels.all { measurer.measure(it, style = labelStyle).size.width <= columnWidthPx } &&
                amounts.all { text -> measurer.measure(text, style = NumberType.title).size.width <= columnWidthPx }
        if (fitsRow) {
            Row(Modifier.fillMaxWidth().height(IntrinsicSize.Min)) {
                Total(R.string.work_planned, planned, Modifier.weight(1f), stacked = false)
                VerticalDivider()
                Total(R.string.work_approved, approved, Modifier.weight(1f), stacked = false)
                VerticalDivider()
                Total(R.string.work_actual, actual, Modifier.weight(1f), stacked = false)
            }
        } else {
            Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Total(R.string.work_planned, planned, Modifier.fillMaxWidth(), stacked = true)
                Total(R.string.work_approved, approved, Modifier.fillMaxWidth(), stacked = true)
                Total(R.string.work_actual, actual, Modifier.fillMaxWidth(), stacked = true)
            }
        }
    }
}

@Composable
private fun Total(
    @StringRes title: Int,
    paise: Long?,
    modifier: Modifier,
    stacked: Boolean,
) {
    val scheme = MaterialTheme.colorScheme
    Box(modifier) {
        if (stacked) {
            Row(
                Modifier.fillMaxWidth().padding(vertical = Scale.sm),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    stringResource(title),
                    Modifier.weight(1f).padding(end = Scale.sm),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
                if (paise != null) Text(MoneyMath.formatRupees(paise), style = NumberType.body, color = scheme.onSurface)
            }
        } else {
            Column(Modifier.padding(horizontal = Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
                Text(
                    stringResource(title),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
                if (paise != null) Text(MoneyMath.formatRupees(paise), style = NumberType.title, color = scheme.onSurface)
            }
        }
    }
}

@Composable
internal fun stamp(
    time: Instant,
    rules: WorkRules,
): String = WorkshopDates.formatStamp(time.toString(), rules.work.timeZone, LocalConfiguration.current.locales[0])

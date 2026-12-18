package com.sankrav.garage.features.work

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedCard
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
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
                if (!state.stale) WorkLink(R.string.work_refresh, enabled = !state.cooling, onClick = model::reload)
            }
            if (rules == null) return@LazyColumn
            items(state.pending, key = { it.id }) { PendingCard(it, rules, model) }
            item("totals") {
                WorkTotals(rules)
                SectionHeader(stringResource(R.string.work_lines_title))
                if (rules.canEdit) Action(R.string.work_add_line, enabled = state.writeable) { model.edit(ItemEditor()) }
                if (rules.desk) {
                    Action(R.string.work_favourites_title, Style.Link, onClick = model.favourites::open)
                }
                if (rules.work.lines.isEmpty()) Text(stringResource(R.string.work_no_lines))
            }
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
internal fun WorkCard(content: @Composable ColumnScope.() -> Unit) {
    OutlinedCard(Modifier.fillMaxWidth(), shape = Scale.tile) {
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
    if (!rules.seePrices) {
        NoticeBanner(stringResource(R.string.work_prices_hidden_banner), Tone.Info)
    } else {
        FlowRow(
            Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            Total(R.string.work_planned, work.plannedTotalPaise)
            Total(R.string.work_approved, work.approvedTotalPaise)
            Total(R.string.work_actual, work.actualTotalPaise)
        }
    }
    when (work.approvalState) {
        "WaitingForApproval" -> NoticeBanner(stringResource(R.string.work_approval_state_waiting_for_approval), Tone.Warning)
        "CustomerDeclinedSome" -> NoticeBanner(stringResource(R.string.work_approval_state_customer_declined_some), Tone.Danger)
    }
}

@Composable
private fun Total(
    @StringRes title: Int,
    paise: Long?,
) {
    Column(Modifier.padding(end = Scale.sm, bottom = Scale.sm)) {
        Text(stringResource(title), style = MaterialTheme.typography.labelLarge)
        if (paise != null) Text(MoneyMath.formatRupees(paise), style = NumberType.title)
    }
}

@Composable
internal fun stamp(
    time: Instant,
    rules: WorkRules,
): String = WorkshopDates.formatStamp(time.toString(), rules.work.timeZone, LocalConfiguration.current.locales[0])

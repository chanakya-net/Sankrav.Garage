package com.sankrav.garage.features.notes

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.text.ErrorText
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant
import java.time.ZoneId

/** No job names, note text or thumbnails in the workshop-wide queue. */
@Composable
internal fun QueueStrip(
    model: NotesModel,
    workspace: Workspace,
    items: List<OutboxItem>,
    offline: Boolean,
    open: (OutboxItem) -> Unit,
) {
    LaunchedEffect(items, model.sheet) { model.reconcileQueue(items) }
    val counts = items.groupingBy { it.state }.eachCount()
    val summary = OutboxState.entries.map { localizedCount((counts[it] ?: 0).toLong()) }
    val scheme = MaterialTheme.colorScheme
    if (items.isNotEmpty()) {
        Column(
            Modifier
                .fillMaxWidth()
                .background(scheme.secondaryContainer)
                .clickable(role = Role.Button) { model.showQueue(true) }
                .heightIn(min = Scale.target)
                .padding(horizontal = Scale.gap, vertical = Scale.sm)
                .testTag("outbox-strip"),
        ) {
            Text(
                stringResource(R.string.sign_out_queue_summary, *summary.toTypedArray()),
                color = scheme.onSecondaryContainer,
                style = MaterialTheme.typography.bodySmall,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
    if (model.sheet && items.isNotEmpty()) {
        GarageSheet(onDismiss = { model.showQueue(false) }, title = stringResource(R.string.outbox_sign_out_title)) {
            Text(stringResource(R.string.sign_out_queue_summary, *summary.toTypedArray()))
            if (offline) Text(stringResource(R.string.outbox_offline))
            model.queueError?.let { NoticeBanner(stringResource(it), Tone.Danger) }
            items.forEach { item ->
                key(item.id) {
                    HorizontalDivider()
                    QueueItem(item, model, workspace, open)
                }
            }
            TextButton(onClick = { model.showQueue(false) }) { Text(stringResource(R.string.done)) }
        }
        if (model.discardId != null && items.any { it.id == model.discardId }) DiscardDialog(model, workspace)
    }
}

@Composable
private fun QueueItem(
    item: OutboxItem,
    model: NotesModel,
    workspace: Workspace,
    open: (OutboxItem) -> Unit,
) {
    val kind = if (item.itemType == OutboxType.NOTE) R.string.jobs_detail_tabs_notes else R.string.jobs_detail_tabs_photos
    val stamp = Instant.ofEpochMilli(item.createdAtEpochMs)
    Text(WorkshopDates.formatInstant(stamp.toString(), ZoneId.systemDefault().id, LocalConfiguration.current.locales[0]))
    if (item.state == OutboxState.BLOCKED) {
        Text(stringResource(kind))
    } else {
        TextButton(onClick = {
            model.showQueue(false)
            open(item)
        }) { Text(stringResource(kind)) }
    }
    QueueActions(item, model, workspace)
}

@Composable
internal fun QueueActions(
    item: OutboxItem,
    model: NotesModel,
    workspace: Workspace,
) {
    val failed = item.state == OutboxState.FAILED
    val color = if (failed) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant
    Text(stringResource(item.stateLabel()), style = MaterialTheme.typography.labelLarge, color = color)
    if (failed) Text(stringResource(ErrorText.forCode(item.errorCode)), color = color)
    if (!item.offersActions()) return
    val cooling = retryCountdown(item.serverRetryAtEpochMs?.let(Instant::ofEpochMilli))
    FlowRow {
        if (model.canRetry(item)) {
            TextButton(onClick = { model.retry(workspace, item) }, enabled = !cooling) {
                Text(stringResource(R.string.app_retry))
            }
        }
        TextButton(onClick = { model.confirmDiscard(item.id) }) {
            Text(stringResource(R.string.photos_discard), color = MaterialTheme.colorScheme.error)
        }
    }
}

/** Matches Photos Tab for notes and photos alike: an item not yet tried offers neither Retry nor Discard. */
internal fun OutboxItem.offersActions() =
    state == OutboxState.FAILED || state == OutboxState.BLOCKED || (state == OutboxState.WAITING && attemptCount > 0)

@Composable
internal fun DiscardDialog(
    model: NotesModel,
    workspace: Workspace,
) {
    ConfirmDialog(
        text =
            ConfirmText(
                title = stringResource(R.string.photos_discard),
                body = stringResource(R.string.photos_discard_body),
                confirm = stringResource(R.string.photos_discard),
                dismiss = stringResource(R.string.work_cancel),
            ),
        onConfirm = { model.discard(workspace) },
        onDismiss = { model.confirmDiscard(null) },
    )
}

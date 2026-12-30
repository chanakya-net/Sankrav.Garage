package com.sankrav.garage.features.documents

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.documents.PdfActions
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** Screen 13: create an intake receipt, open or print frozen versions and manage customer links. */
@Composable
internal fun DocumentsTab(
    model: DocumentsModel,
    workspace: Workspace,
    job: JobDetailDto,
    host: DocumentsHost,
    images: coil3.ImageLoader,
    waitingPhotos: Int? = 0,
) {
    // Keyed on the whole job: a saved customer email changes the detail without a new revision.
    LaunchedEffect(workspace.epoch, job, waitingPhotos) {
        model.bind(workspace, job, host)
        model.uploads(waitingPhotos)
    }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { model.returned() }
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { model.stopChecks() }
    DisposableEffect(model) { onDispose { model.stopChecks() } }
    PdfHandoffEffect(model)
    val state = model.state
    if (!model.matches(workspace, job)) return ListSkeleton(stringResource(R.string.app_loading))
    CompositionLocalProvider(LocalBusy provides (LocalBusy.current || state.busy)) {
        when {
            state.documents == null && state.loadFailed -> {
                ErrorState(
                    title = stringResource(state.error ?: R.string.error_generic),
                    retryLabel = stringResource(R.string.app_retry),
                    onRetry = model::reload,
                )
            }

            state.documents == null -> {
                ListSkeleton(stringResource(R.string.app_loading))
            }

            else -> {
                DocumentsContent(model, state, images, waitingPhotos, host.openPhotos)
            }
        }
        DocumentSheets(model, state, images)
    }
}

@Composable
private fun PdfHandoffEffect(model: DocumentsModel) {
    val context = LocalContext.current
    val handoff = model.state.handoff
    LaunchedEffect(handoff?.id) {
        if (handoff == null) return@LaunchedEffect
        val launched =
            if (handoff.print) {
                PdfActions.printPdf(context, handoff.file, handoff.title)
            } else {
                model.repository?.share(handoff.file)?.let { PdfActions.view(context, it) } == true
            }
        model.handedOff(handoff.id, launched)
    }
}

@Composable
private fun DocumentsContent(
    model: DocumentsModel,
    state: DocumentsState,
    images: coil3.ImageLoader,
    waitingPhotos: Int?,
    openPhotos: () -> Unit,
) {
    val documents = state.documents ?: return
    val showBanners = !state.sheetShowsStatus && (state.notice != null || state.error != null || state.retryAt != null)
    val hasStatus = state.reconcileLinks || !model.desk || showBanners
    val cooling = state.retryAt != null
    Column(Modifier.fillMaxSize().testTag("job-documents")) {
        if (state.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
        LazyColumn(
            contentPadding = PaddingValues(Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            if (hasStatus) item("status") { DocumentsStatus(model, state) }
            items(state.pending, key = { "pending-" + it.id }) { PendingReceipt(model, it) }
            if (state.receipt != null && model.desk) {
                item("receipt") { ReceiptSection(model, state, images, waitingPhotos, openPhotos) }
            }
            item("versions") {
                SectionHeader(
                    text = stringResource(R.string.documents_versions_title),
                    trailing = {
                        IconButton(
                            onClick = model::reload,
                            enabled = !cooling && !LocalBusy.current,
                            modifier = Modifier.testTag("documents-refresh"),
                        ) {
                            Icon(painterResource(R.drawable.ic_refresh_work), stringResource(R.string.documents_refresh))
                        }
                    },
                )
            }
            if (documents.versions.isEmpty()) {
                item("empty") {
                    Text(
                        stringResource(R.string.documents_empty),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
            items(documents.versions, key = { it.id }) { version -> VersionRow(model, state, version) }
        }
    }
}

@Composable
private fun DocumentsStatus(
    model: DocumentsModel,
    state: DocumentsState,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
        // An open sheet shows these itself; its scrim would hide them here and screen readers would hear them twice.
        if (!state.sheetShowsStatus) statusBanners(state)
        if (state.reconcileLinks) NoticeBanner(stringResource(R.string.documents_link_reconcile), Tone.Warning)
        if (!model.desk) NoticeBanner(stringResource(R.string.documents_view_only), Tone.Info)
    }
}

@Composable
private fun PendingReceipt(
    model: DocumentsModel,
    pending: PendingOperation,
) {
    val rejected = pending.state == OperationState.Rejected || !pending.readable
    val message =
        when {
            !pending.readable -> R.string.work_unreadable
            rejected -> R.string.error_document_request_key_reused
            else -> R.string.documents_receipt_unconfirmed
        }
    Column(Modifier.fillMaxWidth().testTag("pending-receipt"), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        NoticeBanner(stringResource(message), Tone.Warning)
        if (!rejected && model.canCreate) {
            Action(R.string.documents_retry_receipt, Style.Secondary, enabled = model.state.retryAt == null) { model.retry(pending.id) }
        }
        Action(R.string.work_forget, Style.Link) { model.forget(pending.id) }
    }
}

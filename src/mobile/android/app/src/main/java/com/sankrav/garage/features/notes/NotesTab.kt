package com.sankrav.garage.features.notes

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.KeyboardClearColumn
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant

@Composable
internal fun NotesTab(
    model: NotesModel,
    workspace: Workspace,
    job: JobDetailDto,
    queue: List<OutboxItem>,
) {
    SideEffect { model.observeJob(job) }
    val pending = pendingNotes(queue, job.notes, job.id, workspace)
    if (!model.sheet && model.discardId != null && pending.any { it.id == model.discardId }) DiscardDialog(model, workspace)
    KeyboardClearColumn(Modifier.fillMaxSize()) {
        LazyColumn(
            Modifier.weight(1f).fillMaxWidth().padding(horizontal = Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            if (pending.isEmpty() && job.notes.isEmpty()) {
                item { Text(stringResource(R.string.jobs_detail_notes_empty), Modifier.padding(vertical = Scale.gap)) }
            }
            items(pending.asReversed(), key = { "local-" + it.id }) { row ->
                if (row.state != OutboxState.BLOCKED) {
                    Note(row.noteBody.orEmpty(), workspace.user.displayName, Instant.ofEpochMilli(row.createdAtEpochMs), job.timeZone)
                }
                QueueActions(row, model, workspace)
                HorizontalDivider()
            }
            items(job.notes.sortedByDescending { it.createdAt }, key = { it.id }) { note ->
                Note(note.body, note.authorName, note.createdAt, job.timeZone)
                HorizontalDivider()
            }
        }
        if (job.workStatus != JobWorkStatus.WorkComplete) Composer(model) { model.add(workspace, job.id) }
    }
}

@Composable
private fun Composer(
    model: NotesModel,
    add: () -> Unit,
) {
    val trimmed = model.draft.text.trim()
    val focus = remember { FocusRequester() }
    // The pager can be recreated as a different pane while staff are entering a note. Restore the cursor
    // from the in-memory TextFieldValue, without putting any customer text into saved instance state.
    LaunchedEffect(focus) {
        if (model.draft.text.isNotEmpty() && !model.submitting) focus.requestFocus()
    }
    Column(
        Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = Scale.gap, vertical = Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        model.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
        OutlinedTextField(
            value = model.draft,
            onValueChange = model::edit,
            modifier = Modifier.fillMaxWidth().focusRequester(focus).testTag("note-body"),
            label = { Text(stringResource(R.string.jobs_detail_note_label)) },
            enabled = !model.submitting,
            maxLines = 3,
            isError = trimmed.length > NOTE_LIMIT,
        )
        if (trimmed.length > NOTE_LIMIT) Text(stringResource(R.string.error_job_invalid_note), color = MaterialTheme.colorScheme.error)
        PrimaryButton(
            text = stringResource(R.string.jobs_detail_add_note),
            onClick = add,
            modifier = Modifier.fillMaxWidth().testTag("add-note"),
            enabled = trimmed.length in 1..NOTE_LIMIT,
            inProgress = model.submitting,
        )
    }
}

@Composable
private fun Note(
    body: String,
    author: String,
    at: Instant,
    zone: String,
) {
    val date = WorkshopDates.formatInstant(at.toString(), zone, LocalConfiguration.current.locales[0])
    Column(Modifier.padding(vertical = Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(body, style = MaterialTheme.typography.bodyLarge)
        Text(
            stringResource(R.string.jobs_detail_by_at, author, date),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

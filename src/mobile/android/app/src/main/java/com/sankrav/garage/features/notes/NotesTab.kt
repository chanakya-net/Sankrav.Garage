package com.sankrav.garage.features.notes

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.withStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.KeyboardClearColumn
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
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
            Modifier.weight(1f).fillMaxWidth(),
            contentPadding = PaddingValues(Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            if (pending.isEmpty() && job.notes.isEmpty()) {
                item { EmptyState(stringResource(R.string.jobs_detail_notes_empty)) }
            }
            items(pending.asReversed(), key = { "local-" + it.id }) { row ->
                PendingNoteCard(row, model, workspace, job.timeZone)
            }
            items(job.notes.sortedByDescending { it.createdAt }, key = { it.id }) { note ->
                NoteCard(note.body, note.authorName, note.createdAt, job.timeZone)
            }
        }
        if (job.workStatus != JobWorkStatus.WorkComplete) Composer(model) { model.add(workspace, job.id) }
    }
}

@Composable
private fun PendingNoteCard(
    row: OutboxItem,
    model: NotesModel,
    workspace: Workspace,
    zone: String,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.tile,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, toneColors(Tone.Warning).accent),
    ) {
        Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            if (row.state != OutboxState.BLOCKED) {
                NoteContent(row.noteBody.orEmpty(), workspace.user.displayName, Instant.ofEpochMilli(row.createdAtEpochMs), zone)
            }
            QueueActions(row, model, workspace)
        }
    }
}

@Composable
private fun NoteCard(
    body: String,
    author: String,
    at: Instant,
    zone: String,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.tile,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.cardPad)) {
            NoteContent(body, author, at, zone)
        }
    }
}

@Composable
private fun NoteContent(
    body: String,
    author: String,
    at: Instant,
    zone: String,
) {
    val date = WorkshopDates.formatStamp(at.toString(), zone, LocalConfiguration.current.locales[0])
    val emphasis = MaterialTheme.typography.labelLarge.fontWeight
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(body, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
        Text(
            buildAnnotatedString {
                withStyle(SpanStyle(fontWeight = emphasis)) { append(author) }
                append(" · ")
                append(date)
            },
            modifier = Modifier.fillMaxWidth(),
            textAlign = TextAlign.End,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun Composer(
    model: NotesModel,
    add: () -> Unit,
) {
    val trimmed = model.draft.text.trim()
    val focus = remember { FocusRequester() }
    val scheme = MaterialTheme.colorScheme
    LaunchedEffect(focus) {
        if (model.draft.text.isNotEmpty() && !model.submitting) focus.requestFocus()
    }
    Surface(Modifier.fillMaxWidth(), color = scheme.surfaceContainerLowest) {
        Column(Modifier.fillMaxWidth()) {
            HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
            Column(
                Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
            ) {
                model.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
                Row(
                    Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(Scale.sm),
                ) {
                    OutlinedTextField(
                        value = model.draft,
                        onValueChange = model::edit,
                        modifier = Modifier.weight(1f).focusRequester(focus).testTag("note-body"),
                        label = { Text(stringResource(R.string.jobs_detail_note_label)) },
                        enabled = !model.submitting,
                        maxLines = 3,
                        isError = trimmed.length > NOTE_LIMIT,
                        shape = Scale.card,
                        colors =
                            OutlinedTextFieldDefaults.colors(
                                unfocusedContainerColor = scheme.surfaceContainerLow,
                                focusedContainerColor = scheme.surfaceContainerLowest,
                            ),
                    )
                    FilledIconButton(
                        onClick = add,
                        modifier = Modifier.size(Scale.target).testTag("add-note"),
                        enabled = trimmed.length in 1..NOTE_LIMIT && !model.submitting,
                    ) {
                        if (model.submitting) {
                            CircularProgressIndicator(Modifier.size(Scale.icon), strokeWidth = Scale.strokeStrong, color = scheme.onPrimary)
                        } else {
                            Icon(painterResource(R.drawable.ic_send), contentDescription = stringResource(R.string.jobs_detail_add_note))
                        }
                    }
                }
                if (trimmed.length > NOTE_LIMIT) {
                    Text(stringResource(R.string.error_job_invalid_note), style = MaterialTheme.typography.bodySmall, color = scheme.error)
                }
            }
        }
    }
}

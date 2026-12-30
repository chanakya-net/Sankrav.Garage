package com.sankrav.garage.features.work

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.WorkField
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.JobLineDto
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.core.work.canRecordUsage
import com.sankrav.garage.theme.Scale

@Composable
internal fun EntryForm(
    draft: EntryDraft,
    rules: WorkRules,
    model: WorkModel,
) {
    val line = rules.work.lines.find { it.id == draft.lineId } ?: return
    var showNote by rememberSaveable(line.id) { mutableStateOf(draft.reason.isNotEmpty()) }
    if (draft.correction) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.work_correction), Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
            Text(
                stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit),
                style = MaterialTheme.typography.labelLarge,
                color = MaterialTheme.colorScheme.primary,
            )
        }
        Text(line.description, style = MaterialTheme.typography.titleSmall)
    } else {
        Text(line.description, style = MaterialTheme.typography.titleLarge)
        if (line.usedQuantity.toBigDecimalOrNull()?.signum() != 0) {
            Text(
                stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
        QuantityField(draft, line, Modifier.weight(1f), model::edit)
        NoteToggle(showNote, draft.reason.isNotBlank()) { showNote = !showNote }
    }
    if (showNote) {
        WorkField(R.string.work_used_note, draft.reason, 300) {
            if (it.length <= 300) model.edit(draft.copy(reason = it))
        }
    }
    EntryActions(draft, line, model)
}

@Composable
private fun NoteToggle(
    expanded: Boolean,
    hasNote: Boolean,
    toggle: () -> Unit,
) {
    val icon =
        when {
            expanded -> R.drawable.ic_expand_more
            hasNote -> R.drawable.ic_work_edit
            else -> R.drawable.ic_add
        }
    TextButton(onClick = toggle, modifier = Modifier.testTag("usage-toggle-note")) {
        Icon(painterResource(icon), null, Modifier.size(Scale.iconSm))
        Text(stringResource(if (expanded || hasNote) R.string.work_used_note else R.string.jobs_detail_add_note))
    }
}

@Composable
private fun QuantityField(
    draft: EntryDraft,
    line: JobLineDto,
    modifier: Modifier,
    edit: (EntryDraft) -> Unit,
) {
    val label = if (draft.correction) R.string.work_corrected_quantity else R.string.work_quantity
    val invalid =
        when {
            draft.quantity.isBlank() -> null
            !draft.correction && draft.amount?.signum() != 1 -> R.string.work_quantity_invalid
            draft.correction && !line.canRecordUsage && draft.amount?.signum() == 1 -> R.string.work_reduce_only
            draft.negative(line) -> R.string.error_work_negative_total
            draft.amount == null -> R.string.error_work_invalid_entry
            else -> null
        }
    GarageTextField(
        draft.quantity,
        { edit(draft.copy(quantity = it, suggested = false)) },
        FieldSpec(
            stringResource(R.string.ui_count, stringResource(label), line.unit),
            error = invalid?.let { stringResource(it) },
            keyboard = KeyboardOptions(keyboardType = KeyboardType.Decimal),
        ),
        modifier.testTag("usage-quantity"),
    )
}

@Composable
private fun EntryActions(
    draft: EntryDraft,
    line: JobLineDto,
    model: WorkModel,
) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
        TextButton(onClick = model::dismiss, enabled = !LocalBusy.current) { Text(stringResource(R.string.work_cancel)) }
        PrimaryButton(
            stringResource(R.string.work_save_used),
            { model.save("") },
            Modifier.weight(1f).testTag("work-submit"),
            enabled = model.state.writeable && draft.valid(line),
        )
    }
}

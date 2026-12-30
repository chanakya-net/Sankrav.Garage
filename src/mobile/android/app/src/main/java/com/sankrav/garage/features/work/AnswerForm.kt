package com.sankrav.garage.features.work

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import com.sankrav.garage.R
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.JobLineDto
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

@Composable
internal fun AnswerForm(
    d: AnswerDraft,
    rules: WorkRules,
    change: (AnswerDraft) -> Unit,
    enabled: Boolean,
    cancel: () -> Unit,
    save: () -> Unit,
) {
    val lines = rules.asked
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(stringResource(R.string.work_record_approval), Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
        Text(
            stringResource(R.string.work_answer_progress, lines.count { it.id in d.choices }.toString(), lines.size.toString()),
            style = NumberType.small,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
    GarageTextField(
        d.name,
        { if (it.length <= 160) change(d.copy(name = it)) },
        FieldSpec(stringResource(R.string.work_approved_by)),
        Modifier.testTag("approval-name"),
    )
    ContactMethod(d.method) { change(d.copy(method = it)) }
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = MaterialTheme.colorScheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column(Modifier.padding(horizontal = Scale.field)) {
            lines.forEachIndexed { index, line ->
                key(line.id) {
                    if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                    ApprovalItem(line, rules.seePrices, d, change)
                }
            }
        }
    }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
        TextButton(onClick = cancel, enabled = !LocalBusy.current) { Text(stringResource(R.string.work_cancel)) }
        PrimaryButton(
            stringResource(R.string.work_save_approval),
            save,
            Modifier.weight(1f).testTag("work-submit"),
            enabled = enabled && d.valid(lines),
        )
    }
}

@Composable
private fun ContactMethod(
    selected: String,
    choose: (String) -> Unit,
) {
    val methods = listOf("Phone", "InPerson", "Message")
    val label = stringResource(R.string.work_method_label)
    val group = Modifier.fillMaxWidth().semantics { contentDescription = label }
    if (LocalDensity.current.fontScale > 1.3f) {
        FlowRow(group.selectableGroup(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            methods.forEach { method ->
                FilterChip(
                    selected == method,
                    { choose(method) },
                    { Text(stringResource(methodLabel(method))) },
                    modifier = Modifier.testTag("method-$method"),
                )
            }
        }
    } else {
        SingleChoiceSegmentedButtonRow(group) {
            methods.forEachIndexed { index, method ->
                SegmentedButton(
                    selected = selected == method,
                    onClick = { choose(method) },
                    shape = SegmentedButtonDefaults.itemShape(index, methods.size),
                    modifier = Modifier.testTag("method-$method"),
                    contentPadding = PaddingValues(horizontal = Scale.xs, vertical = Scale.sm),
                    icon = {},
                ) {
                    Text(stringResource(methodLabel(method)), style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center)
                }
            }
        }
    }
}

@Composable
private fun ApprovalItem(
    line: JobLineDto,
    seePrices: Boolean,
    draft: AnswerDraft,
    change: (AnswerDraft) -> Unit,
) {
    val note = draft.notes[line.id].orEmpty()
    var editing by rememberSaveable(line.id) { mutableStateOf(note.isNotEmpty()) }
    val selected = draft.choices[line.id]
    Column(Modifier.fillMaxWidth().padding(top = Scale.field, bottom = Scale.xs)) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            Column(Modifier.weight(1f)) {
                Text(line.description, style = MaterialTheme.typography.titleSmall)
                Text(
                    line.plannedQuantity + " " + line.unit,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            if (seePrices) line.plannedTotalPaise?.let { Text(MoneyMath.formatRupees(it), style = NumberType.body) }
        }
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            listOf("Approved", "Declined").forEach { decision ->
                DecisionChip(line.id, decision, selected == decision) {
                    change(draft.copy(choices = draft.choices + (line.id to decision)))
                }
            }
            TextButton(
                onClick = { editing = !editing },
                modifier = Modifier.testTag("approval-note-toggle-${line.id}"),
                contentPadding = PaddingValues(horizontal = Scale.xs),
            ) {
                val icon =
                    when {
                        editing -> R.drawable.ic_expand_more
                        note.isNotBlank() -> R.drawable.ic_work_edit
                        else -> R.drawable.ic_add
                    }
                Icon(painterResource(icon), null, Modifier.size(Scale.iconSm))
                Text(
                    stringResource(if (editing || note.isNotBlank()) R.string.work_customer_note else R.string.jobs_detail_add_note),
                    style = MaterialTheme.typography.labelMedium,
                )
            }
        }
        if (editing) {
            GarageTextField(
                note,
                { if (it.length <= 200) change(draft.copy(notes = draft.notes + (line.id to it))) },
                FieldSpec(stringResource(R.string.work_item_note), lines = 2),
                Modifier.padding(bottom = Scale.sm).testTag("approval-note-${line.id}"),
            )
        }
    }
}

@Composable
private fun DecisionChip(
    lineId: String,
    decision: String,
    selected: Boolean,
    choose: () -> Unit,
) {
    val approve = decision == "Approved"
    val colors = toneColors(if (approve) Tone.Success else Tone.Danger)
    FilterChip(
        selected = selected,
        onClick = choose,
        modifier = Modifier.testTag("decision-$lineId-$decision"),
        label = { Text(stringResource(if (approve) R.string.work_approve else R.string.work_decline)) },
        leadingIcon = {
            Icon(painterResource(if (approve) R.drawable.ic_check else R.drawable.ic_close), null, Modifier.size(Scale.iconSm))
        },
        colors =
            FilterChipDefaults.filterChipColors(
                selectedContainerColor = colors.content,
                selectedLabelColor = colors.container,
                selectedLeadingIconColor = colors.container,
                iconColor = colors.content,
            ),
        border = if (selected) null else BorderStroke(Scale.stroke, MaterialTheme.colorScheme.outlineVariant),
    )
}

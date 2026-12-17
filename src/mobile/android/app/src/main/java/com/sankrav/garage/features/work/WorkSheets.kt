package com.sankrav.garage.features.work

import androidx.annotation.StringRes
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.WorkField
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.core.work.declined
import com.sankrav.garage.theme.NumberType

@Composable
internal fun WorkSheets(
    model: WorkModel,
    state: WorkState,
    rules: WorkRules,
) {
    val draft = state.draft ?: return
    key(draft::class, state.review, (draft as? ItemEditor)?.picking) {
        GarageSheet(onDismiss = model::dismiss, modifier = Modifier.testTag("work-sheet")) {
            WorkNotice(model, state)
            when {
                state.review && !state.stale -> {
                    Review(rules, model)
                }

                draft is EntryDraft -> {
                    EntryForm(draft, rules, model)
                }

                draft is FinishDraft -> {
                    FinishForm(draft, rules, model)
                }

                draft is AnswerDraft -> {
                    AnswerForm(draft, rules, model::edit, state.writeable) { model.save("") }
                }

                draft is ItemEditor && draft.picking -> {
                    FavouritePicker(model, rules, draft)
                }

                draft is ItemEditor -> {
                    ItemForm(draft, rules, model)
                }

                draft is RemoveItem -> {
                    RemoveForm(draft, model, rules)
                }

                draft is ForgetDraft -> {
                    Text(stringResource(R.string.work_forget_confirm))
                    Action(R.string.work_forget) { model.save("") }
                }
            }
            if (!state.review || state.stale) Action(R.string.work_cancel, Style.Link, onClick = model::dismiss)
        }
    }
}

@Composable
private fun RemoveForm(
    draft: RemoveItem,
    model: WorkModel,
    rules: WorkRules,
) {
    val item = rules.work.lines.find { it.id == draft.id }
    SectionHeader(stringResource(R.string.work_remove_line_confirm))
    if (item != null) Text(item.description)
    SaveAction(model, R.string.work_remove_line, item != null)
}

@Composable
private fun Review(
    rules: WorkRules,
    model: WorkModel,
) {
    // An unconfirmed save may have committed. Nobody else necessarily changed the job.
    val unconfirmed = model.state.unconfirmed
    SectionHeader(stringResource(if (unconfirmed) R.string.work_review_unconfirmed_title else R.string.jobs_conflict_title))
    Text(stringResource(if (unconfirmed) R.string.work_review_unconfirmed_body else R.string.jobs_conflict_body))
    WorkTotals(rules)
    val d = model.state.draft
    val current = (d as? ItemEditor)?.lineId?.let { id -> rules.work.lines.firstOrNull { it.id == id } }
    if (current != null) {
        SectionHeader(stringResource(R.string.jobs_conflict_theirs))
        ReviewItem(ItemDraft.line(current, rules.setPrices), rules)
    } else if (d !is ItemEditor || d.lineId == null) {
        // A new line may already be saved under the reloaded lines. Show them so it is not added twice.
        if (d is ItemEditor) SectionHeader(stringResource(R.string.jobs_conflict_theirs))
        rules.work.lines.forEach { Text(it.description + " · " + stringResource(R.string.work_used_so_far, it.usedQuantity, it.unit)) }
    }
    if (d is ItemEditor) {
        SectionHeader(stringResource(R.string.jobs_conflict_mine))
        ReviewItem(d.item, rules)
    }
    Action(R.string.jobs_conflict_apply_mine) { model.reviewed(true) }
    Action(R.string.jobs_conflict_keep_theirs, Style.Secondary) { model.reviewed(false) }
}

@Composable
private fun ReviewItem(
    item: ItemDraft,
    rules: WorkRules,
) {
    Text(
        stringResource(kindLabel(item.kind)) + " · " + item.description + " · " + item.quantity + " " + item.unit,
        style = NumberType.body,
    )
    if (rules.setPrices) item.paise?.let { Text(MoneyMath.formatRupees(it), style = NumberType.body) }
    Text(item.reason)
    Text(item.impact)
}

@Composable
private fun EntryForm(
    d: EntryDraft,
    rules: WorkRules,
    model: WorkModel,
) {
    val line = rules.work.lines.find { it.id == d.lineId } ?: return
    SectionHeader(line.description)
    Text(stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit), style = NumberType.body)
    val invalid =
        when {
            d.quantity.isBlank() -> null
            !d.correction && d.amount?.signum() != 1 -> R.string.work_quantity_invalid
            d.negative(line) -> R.string.error_work_negative_total
            d.amount == null || d.amount?.signum() == 0 -> R.string.error_work_invalid_entry
            else -> null
        }
    GarageTextField(
        d.quantity,
        { model.edit(d.copy(quantity = it, confirmed = false)) },
        FieldSpec(
            stringResource(R.string.work_quantity),
            error = invalid?.let { stringResource(it) },
            keyboard = KeyboardOptions(keyboardType = if (d.correction) KeyboardType.Text else KeyboardType.Decimal),
        ),
    )
    val label = if (d.correction) R.string.work_correction_reason else R.string.work_used_note
    val invalidReason = d.correction && d.reason.isNotBlank() && d.reason.trim().length < 3
    WorkField(label, d.reason, 300, error = if (invalidReason) R.string.error_work_invalid_entry else null) {
        model.edit(d.copy(reason = it))
    }
    if (!d.correction && line.declined) {
        DeclinedConfirmation(d, model, d.copy(confirmed = true).valid(line))
    } else {
        SaveAction(model, R.string.work_save_used, d.valid(line))
    }
}

@Composable
private fun DeclinedConfirmation(
    draft: EntryDraft,
    model: WorkModel,
    valid: Boolean,
) {
    var confirming by remember(draft) { mutableStateOf(false) }
    Action(R.string.work_save_used, enabled = model.state.writeable && valid, tag = "work-submit") { confirming = true }
    if (confirming && model.state.writeable) {
        ConfirmDialog(
            ConfirmText(
                title = stringResource(R.string.work_record_used),
                body = stringResource(R.string.work_used_on_declined_confirm),
                confirm = stringResource(R.string.work_record_anyway),
                dismiss = stringResource(R.string.work_cancel),
            ),
            onConfirm = {
                confirming = false
                model.edit(draft.copy(confirmed = true))
                model.save("")
            },
            onDismiss = { confirming = false },
        )
    }
}

@Composable
internal fun AnswerForm(
    d: AnswerDraft,
    rules: WorkRules,
    change: (AnswerDraft) -> Unit,
    enabled: Boolean,
    save: () -> Unit,
) {
    SectionHeader(stringResource(R.string.work_record_approval))
    GarageTextField(
        d.name,
        { change(d.copy(name = it)) },
        FieldSpec(stringResource(R.string.work_approved_by), maxLength = 160),
        Modifier.testTag("approval-name"),
    )
    Text(stringResource(R.string.work_method_label))
    listOf("Phone", "InPerson", "Message").forEach {
        OptionRow(stringResource(methodLabel(it)), d.method == it, { change(d.copy(method = it)) })
    }
    WorkField(R.string.work_evidence_note, d.note, 200) { change(d.copy(note = it)) }
    rules.asked.forEach { line ->
        HorizontalDivider()
        SectionHeader(line.description)
        Text(line.plannedQuantity + " " + line.unit, style = NumberType.body)
        if (rules.seePrices) line.plannedTotalPaise?.let { Text(MoneyMath.formatRupees(it), style = NumberType.body) }
        val selected = d.choices[line.id]
        OptionRow(stringResource(R.string.work_approve), selected == "Approved", {
            change(d.copy(choices = d.choices + (line.id to "Approved")))
        })
        OptionRow(stringResource(R.string.work_decline), selected == "Declined", {
            change(d.copy(choices = d.choices + (line.id to "Declined")))
        })
        WorkField(R.string.work_item_note, d.notes[line.id].orEmpty(), 200) { change(d.copy(notes = d.notes + (line.id to it))) }
    }
    Action(R.string.work_save_approval, enabled = enabled && d.valid(rules.asked), tag = "work-submit", onClick = save)
}

@Composable
private fun FinishForm(
    d: FinishDraft,
    rules: WorkRules,
    model: WorkModel,
) {
    val label = if (d.delivery) R.string.work_deliver_job else R.string.work_complete_job
    SectionHeader(stringResource(label))
    WorkTotals(rules)
    if (d.delivery) {
        rules.work.handover.externalBillNumber
            ?.let { Text(stringResource(R.string.work_bill_number_shown, it)) }
    } else {
        // A differing total needs a reason before Complete job is enabled, so say so instead of only disabling it.
        val explain = stringResource(R.string.error_completion_difference_reason_required)
        GarageTextField(
            d.reason,
            { model.edit(d.copy(reason = it)) },
            FieldSpec(
                stringResource(R.string.work_difference_reason),
                supporting = explain.takeIf { d.reasonNeeded(rules.differs) },
                error = explain.takeIf { d.reasonInvalid },
                maxLength = 500,
                lines = 2,
            ),
        )
        WorkField(R.string.work_bill_number, d.bill, 40) { model.edit(d.copy(bill = it)) }
    }
    SaveAction(model, label, d.valid(rules))
}

/** A reason that is present but too short or too long. */
internal val FinishDraft.reasonInvalid: Boolean
    get() = reason.isNotBlank() && reason.trim().length !in 3..500

/** A completion whose final total differs from the approved total and has no reason yet. */
internal fun FinishDraft.reasonNeeded(differs: Boolean) = !delivery && differs && reason.isBlank()

@Composable
internal fun SaveAction(
    model: WorkModel,
    @StringRes label: Int,
    valid: Boolean,
) {
    val language = LocalConfiguration.current.locales[0].language
    Action(label, enabled = valid && model.state.writeable, tag = "work-submit") { model.save(language) }
}

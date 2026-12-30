package com.sankrav.garage.features.work

import androidx.annotation.StringRes
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.WorkField
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.GarageTextField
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
                    return@GarageSheet
                }

                draft is FinishDraft -> {
                    FinishForm(draft, rules, model)
                }

                draft is AnswerDraft -> {
                    AnswerForm(draft, rules, model::edit, state.writeable, model::dismiss) { model.save("") }
                    return@GarageSheet
                }

                draft is ItemEditor && draft.picking -> {
                    FavouritePicker(model, rules, draft)
                }

                draft is ItemEditor -> {
                    ItemForm(draft, rules, model)
                    return@GarageSheet
                }

                draft is RemoveItem -> {
                    RemoveForm(draft, model, rules)
                }

                draft is ForgetDraft -> {
                    Text(stringResource(R.string.work_forget_confirm))
                    Action(R.string.work_forget) { model.save("") }
                }
            }
            if (!state.review || state.stale) {
                Action(R.string.work_cancel, Style.Link, onClick = model::dismiss)
            }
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

package com.sankrav.garage.features.work

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.ReasonField
import com.sankrav.garage.core.favourites.favouriteStatus
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.Scale

@Composable
internal fun FavouritePicker(
    model: WorkModel,
    rules: WorkRules,
    editor: ItemEditor,
) {
    val favourites = model.favourites
    SectionHeader(stringResource(R.string.work_favourites_title))
    WorkLink(R.string.work_no_favourite) { model.edit(editor.copy(item = editor.item.copy(favouriteId = null), picking = false)) }
    if (!favouriteStatus(favourites)) return
    if (favourites.items.isEmpty()) Text(stringResource(R.string.work_no_favourites))
    favourites.items.forEach { f ->
        HorizontalDivider()
        val item = ItemDraft.favourite(f, rules.setPrices)
        val price = if (rules.seePrices) f.unitPricePaise?.let { MoneyMath.formatRupees(it) }.orEmpty() else ""
        val details = stringResource(kindLabel(f.kind)) + " · " + f.unit + " " + price
        OptionRow(f.description, editor.item.linked(favourites.items, rules.setPrices) == f.id, {
            model.edit(editor.copy(item = item.copy(quantity = editor.item.quantity), picking = false))
        }, supporting = details)
    }
}

@Composable
internal fun ItemForm(
    editor: ItemEditor,
    rules: WorkRules,
    model: WorkModel,
) {
    val item = editor.item
    val change: (ItemDraft) -> Unit = { model.edit(editor.copy(item = it)) }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(
            stringResource(if (editor.lineId != null) R.string.work_edit_line else R.string.work_add_line),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleLarge,
        )
        TextButton(onClick = {
            model.edit(editor.copy(picking = true))
            model.favourites.reload()
        }) {
            Text(stringResource(R.string.work_favourite))
        }
    }
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        listOf("Part", "Labour").forEachIndexed { index, kind ->
            SegmentedButton(
                selected = item.kind == kind,
                onClick = {
                    if (kind != item.kind) {
                        change(item.copy(kind = kind, unit = editor.unitFor(kind), favouriteId = null))
                    }
                },
                shape = SegmentedButtonDefaults.itemShape(index, count = 2),
            ) { Text(stringResource(kindLabel(kind))) }
        }
    }
    GarageTextField(
        item.description,
        { if (it.length <= 200) change(item.copy(description = it)) },
        FieldSpec(stringResource(R.string.work_line_name)),
        Modifier.testTag("line-name"),
    )
    LineAmounts(item, rules.setPrices, change)
    CustomerNotes(item, change)
    val language = LocalConfiguration.current.locales[0].language
    Row(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        TextButton(onClick = model::dismiss, enabled = !LocalBusy.current) { Text(stringResource(R.string.work_cancel)) }
        PrimaryButton(
            stringResource(R.string.work_save_line),
            { model.save(language) },
            Modifier.weight(1f).testTag("work-submit"),
            enabled = item.valid(false, rules.setPrices) && model.state.writeable,
        )
    }
}

@Composable
private fun LineAmounts(
    item: ItemDraft,
    setPrices: Boolean,
    change: (ItemDraft) -> Unit,
) {
    val keyboard = KeyboardOptions(keyboardType = KeyboardType.Decimal)
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.field)) {
        GarageTextField(
            item.quantity,
            { change(item.copy(quantity = it)) },
            FieldSpec(
                stringResource(R.string.work_quantity),
                error = if (item.planned == null) stringResource(R.string.work_quantity_invalid) else null,
                keyboard = keyboard,
            ),
            Modifier.weight(1f).testTag("line-quantity"),
        )
        if (setPrices) {
            val total = item.totalInput
            val error =
                when {
                    total.isBlank() || item.planned == null || item.paise != null -> null
                    !item.rateInRange -> stringResource(R.string.work_price_invalid)
                    else -> stringResource(R.string.work_total_split)
                }
            GarageTextField(
                total,
                { change(item.copy(enteredTotal = it)) },
                FieldSpec(stringResource(R.string.work_total_price), error = error, keyboard = keyboard),
                Modifier.weight(1.3f).testTag("line-total"),
            )
        }
    }
    if (!setPrices) Text(stringResource(R.string.work_prices_hidden_hint))
}

@Composable
private fun CustomerNotes(
    item: ItemDraft,
    change: (ItemDraft) -> Unit,
) {
    var open by rememberSaveable { mutableStateOf(item.reason.isNotBlank() || item.impact.isNotBlank()) }
    val visible = open || !item.validReasons
    TextButton(onClick = { open = !visible }, modifier = Modifier.fillMaxWidth().testTag("line-notes")) {
        Text(stringResource(R.string.work_optional_notes), Modifier.weight(1f))
        Icon(painterResource(R.drawable.ic_expand_more), null, Modifier.size(Scale.icon).rotate(if (visible) 180f else 0f))
    }
    if (visible) {
        ReasonField(R.string.work_reason_needed, item.reason) { change(item.copy(reason = it)) }
        ReasonField(R.string.work_impact_if_not_done, item.impact) { change(item.copy(impact = it)) }
    }
}

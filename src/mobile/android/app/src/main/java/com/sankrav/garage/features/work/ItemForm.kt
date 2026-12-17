package com.sankrav.garage.features.work

import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.ItemFields
import com.sankrav.garage.core.favourites.ItemOptions
import com.sankrav.garage.core.favourites.favouriteStatus
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.WorkRules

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
    SectionHeader(stringResource(if (editor.lineId != null) R.string.work_edit_line else R.string.work_add_line))
    Action(R.string.work_favourite, Style.Secondary) {
        model.edit(editor.copy(picking = true))
        model.favourites.reload()
    }
    val options = ItemOptions(false, rules.setPrices, editor.lineId in rules.missing)
    ItemFields(item, options) { next -> model.edit(editor.copy(item = next)) }
    SaveAction(model, R.string.work_save_line, item.valid(false, rules.setPrices))
}

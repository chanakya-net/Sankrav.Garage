package com.sankrav.garage.core.favourites

import androidx.annotation.StringRes
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.theme.NumberType

internal data class ItemOptions(
    val favourite: Boolean,
    val setPrices: Boolean,
    val required: Boolean = false,
)

@Composable
internal fun ItemFields(
    item: ItemDraft,
    options: ItemOptions,
    change: (ItemDraft) -> Unit,
) {
    Text(stringResource(R.string.work_kind_label))
    listOf("Part", "Labour").forEach { kind ->
        OptionRow(stringResource(kindLabel(kind)), item.kind == kind, { change(item.copy(kind = kind)) })
    }
    WorkField(R.string.work_description, item.description, 200) { change(item.copy(description = it)) }
    if (!options.favourite) {
        val error = if (item.planned == null) stringResource(R.string.work_quantity_invalid) else null
        GarageTextField(
            item.quantity,
            { change(item.copy(quantity = it)) },
            FieldSpec(
                stringResource(R.string.work_quantity),
                error = error,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Decimal),
            ),
        )
    }
    WorkField(R.string.work_unit, item.unit, 16) { change(item.copy(unit = it)) }
    if (options.setPrices) {
        val invalid = item.price.isNotBlank() && item.paise == null
        val error = if (invalid) stringResource(R.string.work_price_invalid) else null
        GarageTextField(
            item.price,
            { change(item.copy(price = it)) },
            FieldSpec(
                stringResource(R.string.work_unit_price),
                error = error,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Decimal),
            ),
        )
        if (!options.favourite) LinePreview(item)
    } else {
        Text(stringResource(R.string.work_prices_hidden_hint))
    }
    Text(stringResource(R.string.work_reason_hint))
    val required = options.required
    ReasonField(R.string.work_reason_needed, item.reason, required) { change(item.copy(reason = it)) }
    ReasonField(R.string.work_impact_if_not_done, item.impact, required) { change(item.copy(impact = it)) }
}

@Composable
private fun ReasonField(
    label: Int,
    value: String,
    required: Boolean,
    change: (String) -> Unit,
) {
    val error =
        when {
            !ItemDraft.validReason(value) -> R.string.error_line_invalid_reason
            required && value.isBlank() -> R.string.error_estimate_reasons_missing
            else -> null
        }
    WorkField(label, value, 500, error, change)
}

@Composable
private fun LinePreview(item: ItemDraft) {
    val quantity = item.planned ?: return
    val price = item.paise ?: return
    Text(
        stringResource(R.string.work_planned) + " · " + MoneyMath.formatRupees(MoneyMath.lineTotalPaise(quantity, price)),
        style = NumberType.body,
    )
}

@Composable
internal fun WorkField(
    @StringRes label: Int,
    value: String,
    limit: Int,
    @StringRes error: Int? = null,
    change: (String) -> Unit,
) {
    GarageTextField(
        value,
        change,
        FieldSpec(
            stringResource(label),
            maxLength = limit,
            error = error?.let { stringResource(it) },
            lines = if (limit >= 200) 2 else 1,
        ),
    )
}

internal fun kindLabel(kind: String) = if (kind == "Part") R.string.work_kind_part else R.string.work_kind_labour

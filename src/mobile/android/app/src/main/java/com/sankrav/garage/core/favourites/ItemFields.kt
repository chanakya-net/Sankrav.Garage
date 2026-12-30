package com.sankrav.garage.core.favourites

import androidx.annotation.StringRes
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.work.ItemDraft

@Composable
internal fun FavouriteFields(
    item: ItemDraft,
    change: (ItemDraft) -> Unit,
) {
    Text(stringResource(R.string.work_kind_label))
    listOf("Part", "Labour").forEach { kind ->
        OptionRow(stringResource(kindLabel(kind)), item.kind == kind, { change(item.copy(kind = kind)) })
    }
    WorkField(R.string.work_description, item.description, 200) { change(item.copy(description = it)) }
    WorkField(R.string.work_unit, item.unit, 16) { change(item.copy(unit = it)) }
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
    Text(stringResource(R.string.work_reason_hint))
    ReasonField(R.string.work_reason_needed, item.reason) { change(item.copy(reason = it)) }
    ReasonField(R.string.work_impact_if_not_done, item.impact) { change(item.copy(impact = it)) }
}

@Composable
internal fun ReasonField(
    label: Int,
    value: String,
    change: (String) -> Unit,
) {
    val error = if (ItemDraft.validReason(value)) null else R.string.error_line_invalid_reason
    WorkField(label, value, 500, error, change)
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

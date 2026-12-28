package com.sankrav.garage.features.work

import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobLineDto
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

@Composable
internal fun WorkLine(
    line: JobLineDto,
    rules: WorkRules,
    model: WorkModel,
) {
    val state = model.state
    val declined = line.status == "Declined"
    WorkCard(danger = declined) {
        LineHeader(line, rules, declined)
        if (declined) NoticeBanner(stringResource(R.string.work_declined_warning), Tone.Danger)
        LineMeta(line)
        LineDetailsWell(line)
        LineWarnings(line, rules, state)
        WorkEntries(line, rules)
        if (rules.canEdit) LineActions(line, rules, model, state, declined)
    }
}

@Composable
private fun LineHeader(
    line: JobLineDto,
    rules: WorkRules,
    declined: Boolean,
) {
    val scheme = MaterialTheme.colorScheme
    val stacked = LocalDensity.current.fontScale > 1.3f
    val planned =
        if (rules.seePrices && line.unitPricePaise != null) {
            stringResource(kindLabel(line.kind)) + " · " + line.plannedQuantity + " " + line.unit + " × " +
                MoneyMath.formatRupees(line.unitPricePaise)
        } else {
            stringResource(kindLabel(line.kind)) + " · " + line.plannedQuantity + " " + line.unit
        }
    val price = if (rules.seePrices && line.plannedTotalPaise != null) MoneyMath.formatRupees(line.plannedTotalPaise) else null
    if (stacked) {
        Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Text(
                line.description,
                style = MaterialTheme.typography.titleMedium,
                color = if (declined) scheme.onSurfaceVariant else scheme.onSurface,
                textDecoration = if (declined) TextDecoration.LineThrough else null,
            )
            Text(planned, style = NumberType.small, color = scheme.onSurfaceVariant)
            if (price != null) Text(price, style = NumberType.title, color = scheme.onSurface)
        }
    } else {
        Row(
            Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.Top,
        ) {
            Column(Modifier.weight(1f).padding(end = Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(
                    line.description,
                    style = MaterialTheme.typography.titleMedium,
                    color = if (declined) scheme.onSurfaceVariant else scheme.onSurface,
                    textDecoration = if (declined) TextDecoration.LineThrough else null,
                )
                Text(planned, style = NumberType.small, color = scheme.onSurfaceVariant)
            }
            if (price != null) Text(price, style = NumberType.title, color = scheme.onSurface)
        }
    }
}

@Composable
private fun LineMeta(line: JobLineDto) {
    val scheme = MaterialTheme.colorScheme
    val colors = toneColors(statusTone(line.status))
    FlowRow(
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Surface(
            shape = Scale.pill,
            color = colors.container,
            contentColor = colors.content,
        ) {
            Row(
                Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
                horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Surface(Modifier.size(Scale.dot), shape = Scale.pill, color = colors.accent) {}
                Text(stringResource(statusLabel(line.status)), style = MaterialTheme.typography.labelMedium)
            }
        }
        Text(
            stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit),
            style = NumberType.small,
            color = scheme.onSurfaceVariant,
        )
    }
    Text(
        stringResource(R.string.work_proposed_by) + " · " + line.proposedByName,
        style = MaterialTheme.typography.bodyMedium,
        color = scheme.onSurfaceVariant,
    )
}

@Composable
private fun LineDetailsWell(line: JobLineDto) {
    val hasWell =
        line.reasonNeeded != null || line.impactIfNotDone != null ||
            line.decision?.customerNote != null || line.decision?.customerComment != null
    if (!hasWell) return
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), shape = Scale.corner, color = scheme.surfaceContainerLow) {
        Column(Modifier.padding(Scale.field), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            line.reasonNeeded?.let { LineDetail(stringResource(R.string.work_reason_needed), it) }
            line.impactIfNotDone?.let { LineDetail(stringResource(R.string.work_impact_if_not_done), it) }
            line.decision?.customerNote?.let {
                Text(
                    stringResource(R.string.work_customer_note) + ": " + it,
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.error,
                )
            }
            line.decision?.customerComment?.let {
                Text(
                    stringResource(R.string.work_customer_comment) + ": " + it,
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurface,
                )
            }
        }
    }
}

@Composable
private fun LineDetail(
    label: String,
    value: String,
) {
    val scheme = MaterialTheme.colorScheme
    Text(
        buildAnnotatedString {
            withStyle(SpanStyle(color = scheme.onSurface, fontWeight = MaterialTheme.typography.labelLarge.fontWeight)) { append(label) }
            append(": ")
            append(value)
        },
        style = MaterialTheme.typography.bodySmall,
        color = scheme.onSurfaceVariant,
    )
}

@Composable
private fun LineActions(
    line: JobLineDto,
    rules: WorkRules,
    model: WorkModel,
    state: WorkState,
    declined: Boolean,
) {
    val enabled = state.writeable && !LocalBusy.current
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        if (!declined) {
            FilledTonalButton(
                onClick = { model.edit(EntryDraft(line.id, false)) },
                enabled = enabled,
                shape = Scale.corner,
                contentPadding = PaddingValues(horizontal = Scale.field, vertical = Scale.sm),
            ) { ActionLabel(R.string.work_record_used) }
        } else {
            LineAction(R.string.work_record_used, enabled) { model.edit(EntryDraft(line.id, false)) }
        }
        LineAction(R.string.work_edit_line, enabled, R.drawable.ic_work_edit) {
            model.edit(ItemEditor(original = ItemDraft.line(line, rules.setPrices), lineId = line.id))
        }
        LineAction(R.string.work_correction, enabled, R.drawable.ic_work_correct) { model.edit(EntryDraft(line.id, true)) }
        if (line.entries.isEmpty()) {
            LineAction(R.string.work_remove_line, enabled) { model.edit(RemoveItem(line.id)) }
        }
    }
}

@Composable
private fun LineAction(
    @StringRes label: Int,
    enabled: Boolean,
    @DrawableRes icon: Int? = null,
    onClick: () -> Unit,
) {
    TextButton(
        onClick = onClick,
        enabled = enabled,
        contentPadding = PaddingValues(horizontal = Scale.xs, vertical = Scale.sm),
    ) {
        if (icon != null) Icon(painterResource(icon), null, Modifier.padding(end = Scale.xs).size(Scale.iconSm))
        ActionLabel(label)
    }
}

@Composable
private fun ActionLabel(
    @StringRes label: Int,
) {
    Text(stringResource(label), style = MaterialTheme.typography.labelMedium, fontWeight = MaterialTheme.typography.labelLarge.fontWeight)
}

@Composable
private fun LineWarnings(
    line: JobLineDto,
    rules: WorkRules,
    state: WorkState,
) {
    val need =
        when (line.need) {
            "NewLine" -> R.string.work_need_new_line
            "MoreQuantity" -> R.string.work_need_more_quantity
            "HigherPrice" -> R.string.work_need_higher_price
            "ChangedAfterDecline" -> R.string.work_need_changed_after_decline
            "UsedMoreThanApproved" -> R.string.work_need_used_more_than_approved
            else -> null
        }
    if (need != null) {
        val accent = MaterialTheme.colorScheme.primary
        Row(horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Icon(painterResource(R.drawable.ic_work_info), null, Modifier.padding(top = Scale.pillPad).size(Scale.iconSm), tint = accent)
            Text(stringResource(need), style = MaterialTheme.typography.bodySmall, color = accent)
        }
    }
    val attention =
        when (line.attention) {
            "UsedOnDeclined" -> R.string.work_attention_used_on_declined
            "UsedWithoutApproval" -> R.string.work_attention_used_without_approval
            else -> null
        }
    if (attention != null) NoticeBanner(stringResource(attention, line.description), Tone.Danger)
    if (line.id in state.blocked) NoticeBanner(stringResource(R.string.work_line_needs_approval_before_completing), Tone.Danger)
    if (line.id in rules.missing) NoticeBanner(stringResource(R.string.error_estimate_reasons_missing), Tone.Warning)
}

@Composable
private fun WorkEntries(
    line: JobLineDto,
    rules: WorkRules,
) {
    if (line.entries.isEmpty()) return
    var expanded by remember(line.id) { mutableStateOf(false) }
    val used = stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit)
    TextButton(onClick = { expanded = !expanded }) { Text(used + " (" + line.entries.size + ")", style = NumberType.small) }
    if (expanded) {
        line.entries.forEach { entry ->
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            val label = if (entry.kind == "Correction") R.string.work_entry_kind_correction else R.string.work_entry_kind_used
            Text(stringResource(label, entry.quantity, line.unit), style = NumberType.body)
            Text(entry.memberName + " · " + stamp(entry.createdAt, rules), style = MaterialTheme.typography.bodySmall)
            entry.reason?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
            if (entry.onDeclinedLine) Text(stringResource(R.string.work_entry_on_declined), color = MaterialTheme.colorScheme.error)
        }
    }
}

private fun statusTone(status: String) =
    when (status) {
        "NeedsApproval" -> Tone.Warning
        "Covered" -> Tone.Success
        "Declined" -> Tone.Danger
        else -> Tone.Info
    }

private fun statusLabel(status: String) =
    when (status) {
        "NotPriced" -> R.string.work_status_not_priced
        "NeedsApproval" -> R.string.work_status_needs_approval
        "Covered" -> R.string.work_status_covered
        "Declined" -> R.string.work_status_declined
        else -> R.string.error_generic
    }

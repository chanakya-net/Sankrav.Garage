package com.sankrav.garage.features.work

import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import androidx.compose.foundation.clickable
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
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.withStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.favourites.kindLabel
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.disclosure
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobLineDto
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.core.work.canCorrectUsage
import com.sankrav.garage.core.work.canRecordUsage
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
    val hasNotes = !line.reasonNeeded.isNullOrBlank() || !line.impactIfNotDone.isNullOrBlank()
    var expanded by remember(line.id) { mutableStateOf(false) }
    val tone = statusTone(line.status)
    val colors = toneColors(tone)
    WorkCard(accent = colors.accent.takeUnless { tone == Tone.Neutral }) {
        val toggle =
            Modifier
                .testTag("line-details-" + line.id)
                .clickable(onClickLabel = stringResource(R.string.ui_more)) { expanded = !expanded }
                .disclosure(expanded) { expanded = !expanded }
        Column(Modifier.fillMaxWidth().then(toggle), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            LineHeader(line, rules)
            Row(verticalAlignment = Alignment.CenterVertically) {
                LineMeta(line, Modifier.weight(1f))
                Icon(
                    painterResource(R.drawable.ic_expand_more),
                    null,
                    Modifier.size(Scale.icon).rotate(if (expanded) 180f else 0f),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        LineWarnings(line, rules, state)
        if (expanded) {
            Text(
                stringResource(R.string.work_proposed_by) + " · " + line.proposedByName,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        LineDetailsWell(line, expanded && hasNotes)
        if (expanded) WorkEntries(line, rules)
        if (rules.canEdit && !declined) LineActions(line, rules, model, state)
        if (expanded && declined && rules.canEdit && line.canCorrectUsage) {
            CorrectionAction(line, model, state.writeable && !LocalBusy.current)
        }
    }
}

@Composable
private fun LineHeader(
    line: JobLineDto,
    rules: WorkRules,
) {
    val scheme = MaterialTheme.colorScheme
    val price = line.plannedTotalPaise?.takeIf { rules.seePrices }?.let(MoneyMath::formatRupees)
    val title: @Composable (Modifier) -> Unit = { modifier ->
        Text(
            line.description,
            modifier = modifier,
            style = MaterialTheme.typography.titleMedium,
            color = scheme.onSurface,
        )
    }
    if (LocalDensity.current.fontScale > 1.3f) {
        title(Modifier)
        if (price != null) Text(price, style = NumberType.title)
    } else {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            title(Modifier.weight(1f))
            if (price != null) Text(price, style = NumberType.title)
        }
    }
}

@Composable
private fun LineMeta(
    line: JobLineDto,
    modifier: Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val colors = toneColors(statusTone(line.status))
    FlowRow(
        modifier = modifier,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            stringResource(kindLabel(line.kind)) + " · " + line.plannedQuantity + " " + line.unit,
            style = MaterialTheme.typography.bodySmall,
            color = scheme.onSurfaceVariant,
        )
        Surface(
            shape = Scale.pill,
            color = scheme.surfaceContainerLowest,
            contentColor = colors.content,
        ) {
            Row(
                Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
                horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                val icon =
                    when (line.status) {
                        "NeedsApproval" -> R.drawable.ic_schedule
                        "Covered" -> R.drawable.ic_check
                        "Declined" -> R.drawable.ic_close
                        else -> R.drawable.ic_work_info
                    }
                Icon(painterResource(icon), null, Modifier.size(Scale.iconSm))
                Text(stringResource(statusLabel(line.status)), style = MaterialTheme.typography.labelMedium)
            }
        }
        Text(
            stringResource(R.string.work_used_so_far, line.usedQuantity, line.unit),
            style = MaterialTheme.typography.bodySmall,
            color = scheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun LineDetailsWell(
    line: JobLineDto,
    showNotes: Boolean,
) {
    if (!showNotes && line.decision?.customerNote == null && line.decision?.customerComment == null) return
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), shape = Scale.corner, color = scheme.surfaceContainerLow) {
        Column(Modifier.padding(Scale.field), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            if (showNotes) {
                line.reasonNeeded?.let { LineDetail(stringResource(R.string.work_reason_needed), it) }
                line.impactIfNotDone?.let { LineDetail(stringResource(R.string.work_impact_if_not_done), it) }
            }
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
) {
    val enabled = state.writeable && !LocalBusy.current
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        if (line.canRecordUsage) {
            FilledTonalButton(
                onClick = { model.edit(EntryDraft.usage(line)) },
                enabled = enabled,
                shape = Scale.corner,
                contentPadding = PaddingValues(horizontal = Scale.field, vertical = Scale.sm),
            ) { ActionLabel(R.string.work_record_used) }
        }
        LineAction(R.string.work_edit_line, enabled, R.drawable.ic_work_edit) {
            model.edit(ItemEditor(original = ItemDraft.line(line, rules.setPrices), lineId = line.id))
        }
        if (line.canCorrectUsage) CorrectionAction(line, model, enabled)
        if (line.entries.isEmpty()) {
            LineAction(R.string.work_remove_line, enabled) { model.edit(RemoveItem(line.id)) }
        }
    }
}

@Composable
private fun CorrectionAction(
    line: JobLineDto,
    model: WorkModel,
    enabled: Boolean,
) {
    LineAction(R.string.work_correction, enabled, R.drawable.ic_work_correct) { model.edit(EntryDraft.correction(line)) }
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
            "NewLine" -> R.string.work_need_new_line.takeUnless { line.status == "NeedsApproval" }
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
    line.entries.forEach { entry ->
        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        val label = if (entry.kind == "Correction") R.string.work_entry_kind_correction else R.string.work_entry_kind_used
        Text(stringResource(label, entry.quantity, line.unit), style = NumberType.body)
        Text(entry.memberName + " · " + stamp(entry.createdAt, rules), style = MaterialTheme.typography.bodySmall)
        entry.reason?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
        if (entry.onDeclinedLine) Text(stringResource(R.string.work_entry_on_declined), color = MaterialTheme.colorScheme.error)
    }
}

private fun statusTone(status: String) =
    when (status) {
        "NeedsApproval" -> Tone.Info
        "Covered" -> Tone.Success
        "Declined" -> Tone.Danger
        else -> Tone.Neutral
    }

private fun statusLabel(status: String) =
    when (status) {
        "NotPriced" -> R.string.work_status_not_priced
        "NeedsApproval" -> R.string.work_status_needs_approval
        "Covered" -> R.string.work_status_covered
        "Declined" -> R.string.work_status_declined
        else -> R.string.error_generic
    }

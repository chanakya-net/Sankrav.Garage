package com.sankrav.garage.features.jobs

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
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
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.text.FuelText
import com.sankrav.garage.core.text.IndianNumber
import com.sankrav.garage.core.ui.DateField
import com.sankrav.garage.core.ui.DateFieldText
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.FuelGauge
import com.sankrav.garage.core.ui.FuelGaugeText
import com.sankrav.garage.core.ui.FuelReading
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.KeyboardClearColumn
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.FUEL_STEPS
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

internal class IntakeActions(
    val start: () -> Unit,
    val edit: (IntakeForm) -> Unit,
    val cancel: () -> Unit,
    val save: () -> Unit,
)

/** The Intake tab: rough estimate card, visual odometer/fuel telemetry, structured notes, and WhatsApp updates. */
@Composable
internal fun IntakeTab(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: IntakeActions,
    messages: @Composable () -> Unit,
) {
    val form = detail.edit
    if (form == null) {
        IntakeSummary(
            job = job,
            canEdit = state.desk && !job.workStatus.workLocked,
            onEdit = actions.start,
        ) { if (state.desk) messages() }
    } else {
        IntakeEditor(form, job.previousOdometerKm, detail.sending, secondsUntil(state.jobRetryAt), actions)
    }
}

@Composable
private fun IntakeSummary(
    job: JobDetailDto,
    canEdit: Boolean,
    onEdit: () -> Unit,
    messages: @Composable () -> Unit,
) {
    val values = IntakeValues.of(job)
    val locale = currentLocale()
    val readings = listOf(IntakeField.Odometer, IntakeField.Fuel)
    val showTelemetry = job.intake.odometerKm != null || job.intake.fuelLevel != null
    val (recorded, allBlank) = IntakeField.entries.partition { values.get(it) != null }
    val details = recorded.filterNot { it in readings || it == IntakeField.Handover }
    val blank = allBlank.filterNot { it == IntakeField.RequestedWork || (showTelemetry && it in readings) }
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(Scale.gap),
        verticalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        val estimate = job.intake.roughEstimatePaise
        if (estimate != null || showTelemetry) {
            val scheme = MaterialTheme.colorScheme
            Surface(
                Modifier.fillMaxWidth(),
                shape = Scale.card,
                color = scheme.surfaceContainerLowest,
                border = BorderStroke(Scale.stroke, scheme.outlineVariant),
            ) {
                Column {
                    if (estimate != null) EstimateRow(estimate)
                    if (showTelemetry) TelemetryRow(job, values, locale)
                }
            }
        }
        DetailsCard(details, blank, values, locale, canEdit, onEdit)
        messages()
    }
}

@Composable
private fun EstimateRow(paise: Long) {
    var expanded by remember(paise) { mutableStateOf(false) }
    val scheme = MaterialTheme.colorScheme
    Box {
        Surface(
            onClick = { expanded = true },
            modifier = Modifier.fillMaxWidth().testTag("estimate-info"),
            color = scheme.primaryContainer,
            contentColor = scheme.onPrimaryContainer,
        ) {
            FlowRow(
                Modifier.padding(horizontal = Scale.gap, vertical = Scale.sm),
                horizontalArrangement = Arrangement.spacedBy(Scale.field),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Text(MoneyMath.formatRupees(paise), style = MaterialTheme.typography.titleLarge)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.xs)) {
                    Text(stringResource(R.string.intake_rough_estimate), style = MaterialTheme.typography.bodyMedium)
                    Icon(painterResource(R.drawable.ic_work_info), null, Modifier.size(Scale.iconSm))
                }
            }
        }
        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            shape = Scale.corner,
            containerColor = scheme.surfaceContainerLowest,
            border = BorderStroke(Scale.stroke, scheme.outlineVariant),
        ) {
            Text(
                stringResource(R.string.intake_estimate_hint),
                modifier = Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs),
                style = MaterialTheme.typography.bodyMedium,
            )
        }
    }
}

@Composable
private fun TelemetryRow(
    job: JobDetailDto,
    values: IntakeValues,
    locale: java.util.Locale,
) {
    val missing = stringResource(R.string.jobs_detail_not_recorded)
    val tint = MaterialTheme.colorScheme.onSurfaceVariant
    FlowRow(
        Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.field),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            Icon(painterResource(R.drawable.ic_odometer), stringResource(IntakeField.Odometer.label), Modifier.size(Scale.icon), tint)
            Text(
                if (job.intake.odometerKm != null) values.display(IntakeField.Odometer, locale).resolve() else missing,
                style = NumberType.small,
            )
        }
        val level = job.intake.fuelLevel
        val fuel = if (level != null) values.display(IntakeField.Fuel, locale).resolve() else missing
        val description = stringResource(R.string.ui_count, stringResource(IntakeField.Fuel.label), fuel)
        Row(
            Modifier.clearAndSetSemantics { contentDescription = description },
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            Icon(painterResource(R.drawable.ic_pump), null, Modifier.size(Scale.icon), tint)
            if (level != null) FuelReading(level, fuel, Modifier.width(Scale.compactFuelWidth))
            Text(if (level != null) "$level/$FUEL_STEPS" else missing, style = NumberType.small)
        }
    }
}

@Composable
private fun DetailsCard(
    details: List<IntakeField>,
    blank: List<IntakeField>,
    values: IntakeValues,
    locale: java.util.Locale,
    canEdit: Boolean,
    onEdit: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            details.forEachIndexed { index, field ->
                if (index > 0) HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
                Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                    Text(stringResource(field.label), style = MaterialTheme.typography.bodySmall, color = scheme.onSurfaceVariant)
                    Text(values.display(field, locale).resolve(), style = MaterialTheme.typography.bodyLarge, color = scheme.onSurface)
                }
            }
            if (blank.isNotEmpty()) {
                if (details.isNotEmpty()) HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
                val names = blank.map { stringResource(it.label) }.joinToString(LIST_SEPARATOR)
                Text(
                    stringResource(R.string.jobs_detail_not_recorded_list, names),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
            }
            if (canEdit) {
                OutlinedButton(
                    onClick = onEdit,
                    modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("edit-intake"),
                    shape = Scale.corner,
                ) { Text(stringResource(R.string.jobs_detail_edit_intake)) }
            }
        }
    }
}

@Composable
private fun IntakeEditor(
    form: IntakeForm,
    previousKm: Int?,
    sending: Boolean,
    wait: Long,
    actions: IntakeActions,
) {
    KeyboardClearColumn(Modifier.fillMaxSize().testTag("intake-editor")) {
        Column(
            Modifier
                .weight(1f)
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            OdometerField(form, previousKm, actions.edit)
            FuelGauge(form.fuel, { actions.edit(form.copy(fuel = it)) }, fuelText(), enabled = !sending)
            NoteField(form.complaint, R.string.intake_complaint, form, sending) { actions.edit(form.copy(complaint = it)) }
            if (form.original.requestedWork != null || form.requestedWork.isNotEmpty()) {
                NoteField(form.requestedWork, R.string.intake_requested_work, form, sending) {
                    actions.edit(form.copy(requestedWork = it))
                }
            }
            NoteField(form.belongings, R.string.intake_belongings, form, sending) { actions.edit(form.copy(belongings = it)) }
            NoteField(form.existingDamage, R.string.intake_existing_damage, form, sending) { actions.edit(form.copy(existingDamage = it)) }
            DateField(
                date = form.handover,
                onDateChange = { actions.edit(form.copy(handover = it)) },
                text =
                    DateFieldText(
                        label = stringResource(R.string.intake_expected_handover),
                        confirm = stringResource(R.string.done),
                        dismiss = stringResource(R.string.jobs_detail_cancel_edit),
                        clear = stringResource(R.string.intake_fuel_clear),
                    ),
            )
        }
        if (wait > 0L) {
            NoticeBanner(
                stringResource(R.string.error_retry_after_seconds, wait.toString()),
                Tone.Warning,
                Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs),
            )
        }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        Row(
            Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.sm),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            TextButton(onClick = actions.cancel, enabled = !sending, modifier = Modifier.heightIn(min = Scale.target)) {
                Text(stringResource(R.string.jobs_detail_cancel_edit))
            }
            Spacer(Modifier.weight(1f))
            PrimaryButton(
                text = stringResource(R.string.jobs_detail_save_intake),
                onClick = actions.save,
                modifier = Modifier.testTag("save-intake"),
                enabled = form.valid && wait == 0L,
                inProgress = sending,
            )
        }
    }
}

@Composable
private fun OdometerField(
    form: IntakeForm,
    previousKm: Int?,
    edit: (IntakeForm) -> Unit,
) {
    val warning =
        previousKm?.takeIf { form.belowPrevious(it) }?.let {
            stringResource(R.string.intake_odometer_warning, IndianNumber.group(it.toLong()))
        }
    GarageTextField(
        value = form.odometer,
        onValueChange = { typed -> edit(form.copy(odometer = typed.filter(Char::isDigit).take(ODOMETER_DIGITS))) },
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_odometer),
                supporting = warning,
                error = form.odometerProblem?.resolve(),
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Next),
            ),
        modifier = Modifier.testTag("odometer"),
    )
}

@Composable
private fun NoteField(
    value: String,
    label: Int,
    form: IntakeForm,
    sending: Boolean,
    onChange: (String) -> Unit,
) {
    GarageTextField(
        value = value,
        onValueChange = onChange,
        spec =
            FieldSpec(
                label = stringResource(label),
                error = form.textProblem(value)?.resolve(),
                maxLength = IntakeForm.MAX_TEXT,
                keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                lines = NOTE_LINES,
                enabled = !sending,
            ),
    )
}

@Composable
private fun fuelText(): FuelGaugeText {
    val levels = (0..FUEL_STEPS).map { FuelText.label(it).resolve() }
    val none = stringResource(R.string.jobs_detail_not_recorded)
    return FuelGaugeText(
        title = stringResource(R.string.intake_fuel),
        clear = stringResource(R.string.intake_fuel_clear),
        describe = { level -> level?.let { levels.getOrNull(it) } ?: none },
    )
}

@Composable
private fun FieldProblem.resolve(): String = stringResource(message, *args.toTypedArray())

private const val NOTE_LINES = 3
private const val ODOMETER_DIGITS = 8
private const val LIST_SEPARATOR = ", "

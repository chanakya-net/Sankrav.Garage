package com.sankrav.garage.features.jobs

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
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
    onDocuments: (() -> Unit)? = null,
    messages: @Composable () -> Unit,
) {
    val form = detail.edit
    if (form == null) {
        IntakeSummary(
            job = job,
            canEdit = state.desk && !job.workStatus.workLocked,
            onEdit = actions.start,
            onDocuments = onDocuments,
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
    onDocuments: (() -> Unit)?,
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
        job.intake.roughEstimatePaise?.let { EstimateCard(it, onDocuments) }
        if (showTelemetry) TelemetryRow(job, values, locale)
        DetailsCard(details, blank, values, locale, canEdit, onEdit)
        messages()
    }
}

@Composable
private fun EstimateCard(
    paise: Long,
    onDocuments: (() -> Unit)?,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.primaryContainer,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            FlowRow(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Column(verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
                    Text(
                        stringResource(R.string.intake_rough_estimate),
                        style = MaterialTheme.typography.bodySmall,
                        color = scheme.onPrimaryContainer,
                    )
                    Text(
                        MoneyMath.formatRupees(paise),
                        style = NumberType.hero,
                        color = scheme.onPrimaryContainer,
                    )
                }
                if (onDocuments != null) {
                    Surface(
                        onClick = onDocuments,
                        shape = Scale.corner,
                        color = scheme.surfaceContainerLowest,
                        contentColor = scheme.onSurface,
                        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
                        modifier = Modifier.heightIn(min = Scale.target),
                    ) {
                        Row(
                            Modifier.padding(horizontal = Scale.field, vertical = Scale.sm),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                        ) {
                            Icon(
                                painterResource(R.drawable.ic_job_book),
                                contentDescription = null,
                                modifier = Modifier.size(Scale.iconSm),
                                tint = scheme.onSurface,
                            )
                            Text(
                                stringResource(R.string.jobs_detail_tabs_documents),
                                style = MaterialTheme.typography.labelMedium,
                                maxLines = 1,
                            )
                        }
                    }
                }
            }
            Text(
                stringResource(R.string.intake_estimate_hint),
                style = MaterialTheme.typography.bodySmall,
                color = scheme.onPrimaryContainer,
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
    val stacked = LocalDensity.current.fontScale > 1.4f
    if (stacked) {
        Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            OdometerCard(job, values, locale, Modifier.fillMaxWidth())
            FuelCard(job, values, locale, Modifier.fillMaxWidth())
        }
    } else {
        Row(
            Modifier.fillMaxWidth().height(IntrinsicSize.Max),
            horizontalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            OdometerCard(job, values, locale, Modifier.weight(1f).fillMaxHeight())
            FuelCard(job, values, locale, Modifier.weight(1f).fillMaxHeight())
        }
    }
}

@Composable
private fun OdometerCard(
    job: JobDetailDto,
    values: IntakeValues,
    locale: java.util.Locale,
    modifier: Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val recorded = job.intake.odometerKm != null
    Surface(
        modifier = modifier,
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Text(
                stringResource(IntakeField.Odometer.label),
                style = MaterialTheme.typography.bodySmall,
                color = scheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                if (recorded) {
                    values.display(IntakeField.Odometer, locale).resolve()
                } else {
                    stringResource(R.string.jobs_detail_not_recorded)
                },
                style = if (recorded) NumberType.title else MaterialTheme.typography.bodyMedium,
                color = if (recorded) scheme.onSurface else scheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun FuelCard(
    job: JobDetailDto,
    values: IntakeValues,
    locale: java.util.Locale,
    modifier: Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val level = job.intake.fuelLevel
    val word = if (level != null) values.display(IntakeField.Fuel, locale).resolve() else stringResource(R.string.jobs_detail_not_recorded)
    val label = if (level != null) stringResource(R.string.ui_count, "$level/$FUEL_STEPS", word) else word
    Surface(
        modifier = modifier,
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            Text(
                stringResource(IntakeField.Fuel.label),
                style = MaterialTheme.typography.bodySmall,
                color = scheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                label,
                style = if (level != null) NumberType.small else MaterialTheme.typography.bodyMedium,
                color = if (level != null) scheme.onSurface else scheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (level != null) FuelReading(level, word)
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

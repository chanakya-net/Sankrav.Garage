package com.sankrav.garage.core.customers

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.theme.Scale

@Composable
internal fun NewVehicleSheet(
    sheet: CustomerSheet.NewVehicle,
    handler: CustomerSheetHandler,
) {
    GarageSheet(onDismiss = handler::dismiss, containerColor = MaterialTheme.colorScheme.surfaceContainerLowest) {
        EntrySheetHeader(stringResource(R.string.intake_vehicle_for, sheet.owner.name), "close-new-vehicle", handler::dismiss)
        val enabled = !sheet.busy
        CustomerField(
            icon = R.drawable.ic_registration,
            value = sheet.form.registration,
            onValueChange = { handler.changeVehicle(sheet.form.copy(registration = registrationInput(it))) },
            spec =
                FieldSpec(
                    label = stringResource(R.string.intake_registration),
                    error = sheet.errors.registration?.let { textOf(it) },
                    maxLength = CustomerLimits.REGISTRATION,
                    keyboard =
                        KeyboardOptions(
                            capitalization = KeyboardCapitalization.Characters,
                            autoCorrectEnabled = false,
                            keyboardType = KeyboardType.Ascii,
                            imeAction = ImeAction.Next,
                        ),
                    enabled = enabled,
                ),
            modifier = Modifier.testTag("vehicle-registration"),
        )
        CustomerField(
            icon = R.drawable.ic_car,
            value = sheet.form.makeModel,
            onValueChange = { handler.changeVehicle(sheet.form.copy(makeModel = it)) },
            spec =
                FieldSpec(
                    label = stringResource(R.string.intake_make_model),
                    error = sheet.errors.makeModel?.let { textOf(it) },
                    maxLength = CustomerLimits.MAKE_MODEL,
                    keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Words, imeAction = ImeAction.Done),
                    onImeAction = handler::saveVehicle,
                    enabled = enabled,
                ),
            modifier = Modifier.testTag("vehicle-make-model"),
        )
        FuelSelector(sheet.form.fuelType, enabled && !LocalBusy.current) {
            handler.changeVehicle(sheet.form.copy(fuelType = it))
        }
        SheetNotice(sheet.notice)
        val wait = retryCountdown(sheet.retryAt)
        sheet.found.forEach { vehicle -> VehicleChoice(vehicle, enabled) { handler.useVehicle(vehicle) } }
        PrimaryButton(
            text = stringResource(R.string.intake_save_vehicle),
            onClick = handler::saveVehicle,
            modifier = Modifier.fillMaxWidth().padding(top = Scale.sm).testTag("save-vehicle"),
            enabled = wait == 0L,
            inProgress = sheet.busy,
            progressLabel = stringResource(R.string.app_loading),
        )
        CancelButton(handler::dismiss)
    }
}

@Composable
private fun FuelSelector(
    selected: FuelType,
    enabled: Boolean,
    onSelect: (FuelType) -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(
            stringResource(R.string.vehicle_fuel_type),
            style = MaterialTheme.typography.labelMedium,
            color = colors.onSurfaceVariant,
        )
        FlowRow(Modifier.fillMaxWidth().selectableGroup(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            FuelType.entries.forEach { fuel ->
                val active = selected == fuel
                val border = if (active) colors.primary else colors.outlineVariant
                Surface(
                    modifier =
                        Modifier
                            .heightIn(min = Scale.target)
                            .selectable(active, enabled = enabled, role = Role.RadioButton) { if (!active) onSelect(fuel) }
                            .padding(vertical = Scale.xs),
                    shape = Scale.pill,
                    color = if (active) colors.primaryContainer else colors.surface,
                    contentColor = if (active) colors.onPrimaryContainer else colors.onSurface,
                    border = BorderStroke(if (active) Scale.strokeStrong else Scale.stroke, border),
                ) {
                    Text(
                        stringResource(fuel.label),
                        Modifier.padding(horizontal = Scale.sm, vertical = Scale.sm),
                        style = MaterialTheme.typography.labelLarge,
                    )
                }
            }
        }
    }
}

/** Finds the new owner. The hint says plainly that earlier jobs stay with the previous owner. */
@Composable
internal fun MoveVehicleSheet(
    sheet: CustomerSheet.MoveVehicle,
    handler: CustomerSheetHandler,
) {
    val plate = PlateFormat.group(sheet.vehicle.registrationNumber)
    GarageSheet(onDismiss = handler::dismiss, title = stringResource(R.string.intake_move_vehicle_title, plate)) {
        Text(
            stringResource(R.string.intake_move_vehicle_hint, sheet.from.name),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        GarageTextField(
            value = sheet.query,
            onValueChange = handler::searchOwners,
            spec =
                FieldSpec(
                    label = stringResource(R.string.intake_search_label),
                    supporting = stringResource(R.string.intake_search_placeholder),
                    keyboard = KeyboardOptions(imeAction = ImeAction.Search),
                    enabled = !sheet.busy,
                ),
            modifier = Modifier.testTag("owner-search"),
        )
        if (sheet.searching || sheet.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
        SheetNotice(sheet.notice)
        val wait = retryCountdown(sheet.retryAt)
        val current = !sheet.busy && !sheet.searching && sheet.ownersFor == sheet.query && wait == 0L
        sheet.owners.forEachIndexed { index, owner ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            OwnerRow(owner, enabled = current) { handler.moveTo(owner) }
        }
        if (!sheet.searching && sheet.query.isNotBlank() && sheet.owners.isEmpty() && sheet.notice == null) {
            Text(
                stringResource(R.string.intake_no_matches),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        CancelButton(handler::dismiss)
    }
}

@Composable
private fun OwnerRow(
    owner: CustomerDto,
    enabled: Boolean,
    onMove: () -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        Column(Modifier.weight(1f)) {
            Text(owner.name, style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onSurface)
            Text(
                PhoneFormat.group(owner.phone),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        FilledTonalButton(
            onClick = onMove,
            enabled = enabled && !LocalBusy.current,
            modifier = Modifier.heightIn(min = Scale.target).testTag("move-here"),
        ) { Text(stringResource(R.string.intake_move_here)) }
    }
}

/** A vehicle the server already holds, offered instead of saving it a second time. */
@Composable
private fun VehicleChoice(
    vehicle: VehicleDto,
    enabled: Boolean,
    onPick: () -> Unit,
) {
    VehicleLine(
        vehicle,
        Modifier
            .clickable(enabled = enabled && !LocalBusy.current, role = Role.Button, onClick = onPick)
            .testTag("found-vehicle"),
    ) {
        Icon(painterResource(R.drawable.ic_chevron_right), contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

/** Plate first, then make and model, with an optional trailing action. */
@Composable
internal fun VehicleLine(
    vehicle: VehicleDto,
    modifier: Modifier = Modifier,
    trailing: @Composable RowScope.() -> Unit = {},
) {
    Row(
        modifier = modifier.fillMaxWidth().heightIn(min = Scale.control).padding(vertical = Scale.xs),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        PlateBadge(vehicle.registrationNumber)
        Text(
            vehicle.makeModel.orEmpty(),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        trailing()
    }
}

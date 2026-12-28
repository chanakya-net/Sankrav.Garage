package com.sankrav.garage.core.customers

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant
import java.util.Locale

/** Shows whichever customer or vehicle sheet [sheet] describes; nothing when it is null. [workshop] is the active one's name. */
@Composable
internal fun CustomerSheetHost(
    sheet: CustomerSheet?,
    handler: CustomerSheetHandler,
    workshop: String,
) {
    when (sheet) {
        null -> Unit
        is CustomerSheet.NewCustomer -> CreateCustomerSheet(sheet, handler, workshop)
        is CustomerSheet.NewVehicle -> NewVehicleSheet(sheet, handler)
        is CustomerSheet.EditCustomer -> EditCustomerSheet(sheet, handler, workshop)
        is CustomerSheet.MoveVehicle -> MoveVehicleSheet(sheet, handler)
    }
}

/** A compiled string with its arguments, or workshop data as recorded. */
@Composable
internal fun textOf(value: TextValue): String =
    when (value) {
        is TextValue.Literal -> value.text
        is TextValue.Resource -> stringResource(value.id, *value.args.toTypedArray())
    }

/** The form, or the choice between customers who already use the number. */
@Composable
private fun CreateCustomerSheet(
    sheet: CustomerSheet.NewCustomer,
    handler: CustomerSheetHandler,
    workshop: String,
) {
    if (sheet.matches == null) NewCustomerSheet(sheet, handler, workshop) else SharedPhoneSheet(sheet, handler)
}

@Composable
private fun NewCustomerSheet(
    sheet: CustomerSheet.NewCustomer,
    handler: CustomerSheetHandler,
    workshop: String,
) {
    GarageSheet(onDismiss = handler::dismiss, containerColor = MaterialTheme.colorScheme.surfaceContainerLowest) {
        NewCustomerContent(sheet, handler, workshop)
    }
}

@Composable
internal fun NewCustomerContent(
    sheet: CustomerSheet.NewCustomer,
    handler: CustomerSheetHandler,
    workshop: String,
) {
    EntrySheetHeader(stringResource(R.string.intake_new_customer), "close-new-customer", handler::dismiss)
    CustomerFields(sheet.form, sheet.errors, !sheet.busy, handler::changeCustomer, handler::saveCustomer, creating = true)
    CustomerConsentCard(sheet.form, workshop, !sheet.busy, handler::changeCustomer)
    SheetNotice(sheet.notice)
    val wait = retryCountdown(sheet.retryAt)
    PrimaryButton(
        text = stringResource(R.string.intake_save_customer),
        onClick = handler::saveCustomer,
        modifier = Modifier.fillMaxWidth().padding(top = Scale.sm).testTag("save-customer"),
        enabled = wait == 0L,
        inProgress = sheet.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
    CancelButton(handler::dismiss)
}

/** Customers already using the number. Staff choose one or explicitly create another; nothing is merged. */
@Composable
private fun SharedPhoneSheet(
    sheet: CustomerSheet.NewCustomer,
    handler: CustomerSheetHandler,
) {
    val matches = sheet.matches.orEmpty()
    val title = if (matches.isEmpty()) R.string.intake_new_customer else R.string.intake_phone_matches_title
    GarageSheet(onDismiss = handler::dismiss, title = stringResource(title)) {
        SheetNotice(sheet.notice)
        val wait = retryCountdown(sheet.retryAt)
        if (matches.isNotEmpty()) {
            Text(
                stringResource(R.string.intake_phone_matches_body),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        matches.forEachIndexed { index, match ->
            if (index > 0) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            PhoneMatch(match, enabled = !sheet.busy) { handler.useCustomer(match) }
        }
        OutlinedButton(
            onClick = handler::createAnyway,
            modifier = Modifier.fillMaxWidth().heightIn(min = Scale.control).testTag("create-anyway"),
            enabled = !sheet.busy && wait == 0L,
            shape = Scale.corner,
        ) { Text(stringResource(R.string.intake_create_anyway), style = MaterialTheme.typography.labelLarge) }
        CancelButton(handler::dismiss)
    }
}

@Composable
private fun PhoneMatch(
    customer: CustomerDto,
    enabled: Boolean,
    onUse: () -> Unit,
) {
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(customer.name, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onSurface)
        Text(
            PhoneFormat.group(customer.phone),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            customer.vehicles.forEach { PlateBadge(it.registrationNumber) }
            if (customer.vehicles.isEmpty()) {
                Text(
                    stringResource(R.string.intake_no_vehicles),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        FilledTonalButton(
            onClick = onUse,
            modifier = Modifier.heightIn(min = Scale.target).testTag("use-customer"),
            enabled = enabled,
        ) { Text(stringResource(R.string.intake_use_this_customer)) }
    }
}

@Composable
private fun EditCustomerSheet(
    sheet: CustomerSheet.EditCustomer,
    handler: CustomerSheetHandler,
    workshop: String,
) {
    GarageSheet(onDismiss = handler::dismiss, title = stringResource(R.string.intake_edit_customer)) {
        CustomerFields(sheet.form, sheet.errors, !sheet.busy, handler::changeCustomer, handler::saveEdit)
        MessagesConsent(sheet.form, workshop, !sheet.busy, handler::changeCustomer)
        SheetNotice(sheet.notice)
        val wait = retryCountdown(sheet.retryAt)
        PrimaryButton(
            text = stringResource(R.string.intake_save_changes),
            onClick = handler::saveEdit,
            modifier = Modifier.fillMaxWidth().testTag("save-customer-edit"),
            enabled = wait == 0L,
            inProgress = sheet.busy,
            progressLabel = stringResource(R.string.app_loading),
        )
        CancelButton(handler::dismiss)
        sheet.customer.vehicles.forEach { vehicle ->
            HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            VehicleLine(vehicle) {
                TextButton(
                    onClick = { handler.moveVehicle(vehicle, sheet.customer) },
                    enabled = !sheet.busy,
                    modifier = Modifier.heightIn(min = Scale.target).testTag("start-move-vehicle"),
                ) { Text(stringResource(R.string.intake_move_vehicle)) }
            }
        }
    }
}

/** Name, phone and optional email with the keyboard moving field to field and saving from the last one. */
@Composable
private fun CustomerFields(
    form: CustomerForm,
    errors: CustomerErrors,
    enabled: Boolean,
    onChange: (CustomerForm) -> Unit,
    onSubmit: () -> Unit,
    creating: Boolean = false,
) {
    CustomerField(
        icon = R.drawable.ic_customer_name.takeIf { creating },
        value = form.name,
        onValueChange = { onChange(form.copy(name = it)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_customer_name),
                error = errors.name?.let { textOf(it) },
                maxLength = CustomerLimits.NAME,
                keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Words, imeAction = ImeAction.Next),
                enabled = enabled,
            ),
        modifier = Modifier.testTag("customer-name"),
    )
    CustomerField(
        icon = R.drawable.ic_customer_phone.takeIf { creating },
        value = form.phone,
        onValueChange = { onChange(form.copy(phone = it)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_customer_phone),
                supporting = stringResource(R.string.intake_customer_phone_hint),
                error = errors.phone?.let { textOf(it) },
                maxLength = CustomerLimits.PHONE,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Phone, imeAction = ImeAction.Next),
                enabled = enabled,
            ),
        modifier = Modifier.testTag("customer-phone"),
    )
    CustomerField(
        icon = R.drawable.ic_customer_email.takeIf { creating },
        value = form.email,
        onValueChange = { onChange(form.copy(email = it)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_customer_email),
                supporting = stringResource(R.string.intake_customer_email_hint),
                error = errors.email?.let { textOf(it) },
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Email, autoCorrectEnabled = false, imeAction = ImeAction.Done),
                onImeAction = onSubmit,
                enabled = enabled,
            ),
        modifier = Modifier.testTag("customer-email"),
    )
}

/** Whether the customer agrees to WhatsApp messages. Nothing is sent until the form is saved. */
@Composable
private fun MessagesConsent(
    form: CustomerForm,
    workshop: String,
    enabled: Boolean,
    onChange: (CustomerForm) -> Unit,
) {
    SwitchRow(
        text = stringResource(R.string.intake_messages_consent, workshop),
        checked = form.messagesAllowed,
        onCheckedChange = { onChange(form.copy(messagesAllowed = it)) },
        modifier = Modifier.testTag("customer-messages"),
        supporting = stringResource(R.string.intake_messages_consent_hint),
        enabled = enabled,
    )
}

/** Rejections in the danger tone; an unconfirmed save in the warning tone, since it may well have worked. */
@Composable
internal fun SheetNotice(notice: TextValue?) {
    if (notice == null) return
    NoticeBanner(textOf(notice), if (notice == UNCONFIRMED) Tone.Warning else Tone.Danger)
}

/**
 * Seconds left of the server's Retry-After, shown as a countdown while it runs. Callers disable their send buttons
 * until it returns 0; the editor refuses the send as well.
 */
@Composable
internal fun retryCountdown(retryAt: Instant?): Long {
    val seconds = secondsUntil(retryAt)
    if (seconds > 0L) {
        Text(
            stringResource(R.string.error_retry_after_seconds, seconds.toString()),
            modifier = Modifier.testTag("retry-countdown"),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
    return seconds
}

@Composable
internal fun CancelButton(onClick: () -> Unit) {
    TextButton(onClick = onClick, modifier = Modifier.fillMaxWidth().heightIn(min = Scale.target)) {
        Text(stringResource(R.string.intake_cancel), style = MaterialTheme.typography.labelLarge)
    }
}

/** Registration as typed, in capitals, the way the server stores it. */
internal fun registrationInput(text: String): String = text.uppercase(Locale.ROOT)

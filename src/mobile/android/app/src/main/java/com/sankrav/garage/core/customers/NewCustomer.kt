package com.sankrav.garage.core.customers

import androidx.annotation.DrawableRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LabelledTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

@Composable
internal fun NewCustomerHeader(onClose: () -> Unit) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(
            stringResource(R.string.intake_new_customer),
            Modifier.weight(1f).semantics { heading() },
            style = MaterialTheme.typography.headlineSmall,
            color = MaterialTheme.colorScheme.onSurface,
        )
        IconButton(onClick = onClose, modifier = Modifier.testTag("close-new-customer")) {
            Icon(
                painterResource(R.drawable.ic_close),
                stringResource(R.string.app_close),
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
internal fun CustomerField(
    @DrawableRes icon: Int?,
    value: String,
    onValueChange: (String) -> Unit,
    spec: FieldSpec,
    modifier: Modifier,
) {
    if (icon == null) {
        GarageTextField(value, onValueChange, spec, modifier)
        return
    }
    val phone = spec.keyboard.keyboardType == androidx.compose.ui.text.input.KeyboardType.Phone
    // The supporting text still explains +91 when space is needed for the full number.
    if (phone && LocalDensity.current.fontScale >= 1.5f) {
        LabelledTextField(value, onValueChange, spec, modifier, showHint = false, leadingIcon = null)
        return
    }
    LabelledTextField(value, onValueChange, spec, modifier, showHint = !phone) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            val prefix = phone && PhoneFormat.showIndiaPrefix(value)
            if (prefix) IndiaPrefix()
            Icon(painterResource(icon), null, Modifier.padding(end = if (prefix) Scale.sm else Scale.none).size(Scale.icon))
        }
    }
}

@Composable
private fun IndiaPrefix() {
    val colors = MaterialTheme.colorScheme
    Surface(
        Modifier.padding(start = Scale.sm).testTag("india-prefix"),
        color = colors.surfaceContainerLow,
        shape = Scale.corner,
    ) {
        Text(
            INDIA_PREFIX,
            modifier = Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
            style = MaterialTheme.typography.labelMedium,
            color = colors.onSurface,
            maxLines = 1,
        )
    }
    VerticalDivider(Modifier.height(Scale.section), color = colors.outlineVariant)
}

private const val INDIA_PREFIX = "🇮🇳  +91"

@Composable
internal fun CustomerConsentCard(
    form: CustomerForm,
    workshop: String,
    enabled: Boolean,
    onChange: (CustomerForm) -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val active = enabled && !LocalBusy.current
    Surface(
        shape = Scale.corner,
        color = colors.surfaceContainerLow,
        border = BorderStroke(Scale.stroke, colors.outlineVariant),
    ) {
        Row(
            Modifier
                .fillMaxWidth()
                .testTag("customer-messages")
                .toggleable(form.messagesAllowed, enabled = active, role = Role.Switch) { onChange(form.copy(messagesAllowed = it)) }
                .padding(Scale.field),
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        ) {
            Icon(
                painterResource(R.drawable.ic_customer_messages),
                null,
                Modifier.size(Scale.iconLg),
                tint = toneColors(Tone.Success).accent,
            )
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
                Text(
                    stringResource(R.string.customer_vehicle_updates, workshop),
                    style = MaterialTheme.typography.bodyMedium,
                    color = colors.onSurface,
                )
                Text(
                    stringResource(R.string.customer_ask_first),
                    style = MaterialTheme.typography.bodySmall,
                    color = colors.onSurfaceVariant,
                )
            }
            Switch(form.messagesAllowed, onCheckedChange = null, Modifier.align(Alignment.CenterVertically), enabled = active)
        }
    }
}

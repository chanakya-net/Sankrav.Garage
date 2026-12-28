package com.sankrav.garage.core.ui

import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.KeyboardActionHandler
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.foundation.text.input.TextObfuscationMode
import androidx.compose.foundation.text.input.setTextAndPlaceCursorAtEnd
import androidx.compose.material3.DatePicker
import androidx.compose.material3.DatePickerDefaults
import androidx.compose.material3.DatePickerDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedSecureTextField
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.SelectableDates
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberDatePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.error
import androidx.compose.ui.semantics.hintText
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.theme.Scale
import java.text.NumberFormat
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/** Labels for the show and hide password toggle; present only on secret fields. */
internal data class SecretToggle(
    val show: String,
    val hide: String,
)

/**
 * Everything about a text field except its value. [maxLength] adds a character counter that turns to the error
 * colour past the limit; input is never cut silently. [lines] above 1 makes the field multiline. [onImeAction] runs
 * for the keyboard action set in [keyboard]; when null the keyboard's default (such as moving to the next field)
 * applies.
 */
internal data class FieldSpec(
    val label: String,
    val supporting: String? = null,
    val error: String? = null,
    val maxLength: Int? = null,
    val keyboard: KeyboardOptions = KeyboardOptions.Default,
    val onImeAction: (() -> Unit)? = null,
    val lines: Int = 1,
    val secret: SecretToggle? = null,
    val enabled: Boolean = true,
)

/**
 * Outlined text field with label, supporting or error text, counter and keyboard options. Secret fields use the
 * platform secure field; the visibility toggle changes only how the text is drawn, so the text, cursor and focus
 * stay where they were. The value is never written to saved instance state.
 */
@Composable
internal fun GarageTextField(
    value: String,
    onValueChange: (String) -> Unit,
    spec: FieldSpec,
    modifier: Modifier = Modifier,
) {
    if (spec.secret != null) {
        SecretField(value, onValueChange, spec, spec.secret, modifier)
        return
    }
    val action = spec.onImeAction
    OutlinedTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = modifier.fillMaxWidth(),
        enabled = spec.enabled && !LocalBusy.current,
        label = { Text(spec.label) },
        supportingText = support(spec, value),
        isError = isError(spec, value),
        keyboardOptions = spec.keyboard,
        keyboardActions = if (action != null) KeyboardActions(onAny = { action() }) else KeyboardActions.Default,
        singleLine = spec.lines == 1,
        minLines = spec.lines,
    )
}

/** Persistent label with a separate hint. Multiline notes grow with their content. */
@Composable
internal fun LabelledTextField(
    value: String,
    onValueChange: (String) -> Unit,
    spec: FieldSpec,
    modifier: Modifier = Modifier,
    hint: String? = spec.label,
    leadingIcon: (@Composable () -> Unit)? = null,
) {
    val colors = MaterialTheme.colorScheme
    val action = spec.onImeAction
    val multiline = spec.lines > 1
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(
            spec.label,
            Modifier.clearAndSetSemantics {},
            style = MaterialTheme.typography.labelMedium,
            color = colors.onSurface,
        )
        OutlinedTextField(
            value = value,
            onValueChange = onValueChange,
            modifier =
                modifier.fillMaxWidth().semantics {
                    // Keep the label on the input alongside its editable value.
                    hintText = spec.label
                    spec.error?.let { error(it) }
                },
            enabled = spec.enabled && !LocalBusy.current,
            leadingIcon = leadingIcon,
            placeholder =
                hint?.let { placeholder ->
                    {
                        Text(
                            placeholder,
                            Modifier.clearAndSetSemantics {},
                            maxLines = spec.lines,
                            overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis,
                        )
                    }
                },
            supportingText = support(spec, value, reserveCounter = !multiline),
            isError = isError(spec, value),
            keyboardOptions = spec.keyboard,
            keyboardActions = if (action != null) KeyboardActions(onAny = { action() }) else KeyboardActions.Default,
            singleLine = !multiline,
            minLines = spec.lines,
            textStyle = MaterialTheme.typography.bodyMedium,
            shape = Scale.corner,
            colors =
                OutlinedTextFieldDefaults.colors(
                    unfocusedBorderColor = colors.outline,
                    focusedContainerColor = colors.surfaceContainerLowest,
                    unfocusedContainerColor = colors.surfaceContainerLowest,
                ),
        )
    }
}

@Composable
private fun SecretField(
    value: String,
    onValueChange: (String) -> Unit,
    spec: FieldSpec,
    labels: SecretToggle,
    modifier: Modifier,
) {
    var visible by rememberSaveable { mutableStateOf(false) }
    val state = remember { TextFieldState(value) }
    val latest by rememberUpdatedState(value)
    val change by rememberUpdatedState(onValueChange)
    LaunchedEffect(value) {
        if (state.text.toString() != value) state.setTextAndPlaceCursorAtEnd(value)
    }
    LaunchedEffect(state) {
        snapshotFlow { state.text.toString() }.collect { if (it != latest) change(it) }
    }
    val action = spec.onImeAction
    OutlinedSecureTextField(
        state = state,
        modifier = modifier.fillMaxWidth(),
        enabled = spec.enabled && !LocalBusy.current,
        label = { Text(spec.label) },
        supportingText = support(spec, value),
        isError = isError(spec, value),
        textObfuscationMode = if (visible) TextObfuscationMode.Visible else TextObfuscationMode.RevealLastTyped,
        keyboardOptions = spec.keyboard,
        onKeyboardAction = action?.let { run -> KeyboardActionHandler { run() } },
        trailingIcon = { SecretButton(visible, labels) { visible = !visible } },
    )
}

private fun isError(
    spec: FieldSpec,
    value: String,
) = spec.error != null || (spec.maxLength != null && value.length > spec.maxLength)

/**
 * The supporting line. A limited field always keeps the line, so the counter appearing never pushes the next field
 * down; the counter itself shows only near the limit, where it helps (see [showsCounter]).
 */
private fun support(
    spec: FieldSpec,
    value: String,
    reserveCounter: Boolean = true,
): (@Composable () -> Unit)? {
    val max = spec.maxLength
    val counter = max?.takeIf { showsCounter(value.length, it) }?.let { counterText(value.length, it) }
    val message = spec.error ?: spec.supporting
    if (message == null && counter == null && (!reserveCounter || max == null)) return null
    return { FieldSupport(message, counter, max) }
}

/** The counter is clutter on a short name or phone; it appears once the text passes 80% of [max]. */
internal fun showsCounter(
    length: Int,
    max: Int,
): Boolean = length * COUNTER_DENOMINATOR > max * COUNTER_NUMERATOR

@Composable
private fun FieldSupport(
    message: String?,
    counter: String?,
    max: Int?,
) {
    Row {
        Text(message.orEmpty(), Modifier.weight(1f))
        if (counter != null && max != null) {
            // Announced once when it appears: the limit, not every keystroke's count.
            val limit = stringResource(R.string.validation_too_long, NumberFormat.getIntegerInstance().format(max))
            Text(
                counter,
                Modifier.semantics {
                    contentDescription = limit
                    liveRegion = LiveRegionMode.Polite
                },
            )
        }
    }
}

@Composable
private fun SecretButton(
    visible: Boolean,
    labels: SecretToggle,
    toggle: () -> Unit,
) {
    IconButton(onClick = toggle) {
        Icon(
            painter = painterResource(if (visible) R.drawable.ic_visibility_off else R.drawable.ic_visibility),
            contentDescription = if (visible) labels.hide else labels.show,
        )
    }
}

private fun counterText(
    length: Int,
    max: Int,
): String {
    val numbers = NumberFormat.getIntegerInstance()
    return numbers.format(length) + COUNTER_SEPARATOR + numbers.format(max)
}

private const val COUNTER_SEPARATOR = " / "
private const val COUNTER_NUMERATOR = 4
private const val COUNTER_DENOMINATOR = 5

/** Labels for [DateField] and its picker dialog. [clear] adds a Clear button for optional dates. */
internal data class DateFieldText(
    val label: String,
    val confirm: String,
    val dismiss: String,
    val clear: String? = null,
)

/**
 * A read-only field that opens the Material 3 date picker. Dates are calendar dates without a time zone, matched to
 * the picker's UTC midnight.
 */
@Composable
internal fun DateField(
    date: LocalDate?,
    onDateChange: (LocalDate?) -> Unit,
    text: DateFieldText,
    modifier: Modifier = Modifier,
    error: String? = null,
    selectableDates: SelectableDates = DatePickerDefaults.AllDates,
) {
    var open by rememberSaveable { mutableStateOf(false) }
    val enabled = !LocalBusy.current
    val source = remember { MutableInteractionSource() }
    LaunchedEffect(source, enabled) {
        source.interactions.collect { if (it is PressInteraction.Release && enabled) open = true }
    }
    val locale = LocalConfiguration.current.locales[0]
    val formatter = remember(locale) { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM).withLocale(locale) }
    val surface = MaterialTheme.colorScheme.surfaceContainerLowest
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(text.label, Modifier.clearAndSetSemantics {}, style = MaterialTheme.typography.labelMedium)
        OutlinedTextField(
            value = date?.format(formatter).orEmpty(),
            onValueChange = {},
            modifier =
                modifier.fillMaxWidth().semantics {
                    hintText = text.label
                    onClick(text.label) {
                        open = enabled
                        enabled
                    }
                },
            enabled = enabled,
            readOnly = true,
            placeholder = { Text(text.label, Modifier.clearAndSetSemantics {}) },
            shape = Scale.corner,
            colors = OutlinedTextFieldDefaults.colors(focusedContainerColor = surface, unfocusedContainerColor = surface),
            supportingText = error?.let { { Text(it) } },
            isError = error != null,
            singleLine = true,
            interactionSource = source,
            trailingIcon = {
                IconButton(onClick = { open = true }, enabled = enabled) {
                    Icon(painterResource(R.drawable.ic_calendar), contentDescription = text.label)
                }
            },
        )
    }
    if (open) {
        DatePickerSheet(date, text, selectableDates, { open = false }) { onDateChange(it) }
    }
}

@Composable
private fun DatePickerSheet(
    date: LocalDate?,
    text: DateFieldText,
    selectableDates: SelectableDates,
    close: () -> Unit,
    pick: (LocalDate?) -> Unit,
) {
    val state =
        rememberDatePickerState(
            initialSelectedDateMillis = date?.atStartOfDay(ZoneOffset.UTC)?.toInstant()?.toEpochMilli(),
            selectableDates = selectableDates,
        )
    DatePickerDialog(
        onDismissRequest = close,
        confirmButton = {
            // Material measures each action slot as one child. Give all three buttons one wrapping layout.
            DateActions(
                text,
                close,
                clear = {
                    pick(null)
                    close()
                },
            ) {
                state.selectedDateMillis?.let { pick(Instant.ofEpochMilli(it).atZone(ZoneOffset.UTC).toLocalDate()) }
                close()
            }
        },
    ) {
        DatePicker(state = state)
    }
}

@Composable
internal fun DateActions(
    text: DateFieldText,
    close: () -> Unit,
    clear: () -> Unit,
    confirm: () -> Unit,
) {
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
        text.clear?.let { TextButton(onClick = clear) { Text(it) } }
        TextButton(onClick = close) { Text(text.dismiss) }
        TextButton(onClick = confirm) { Text(text.confirm) }
    }
}

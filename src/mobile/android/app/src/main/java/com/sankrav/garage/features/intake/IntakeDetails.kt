package com.sankrav.garage.features.intake

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SelectableDates
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.customers.textOf
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.text.FuelText
import com.sankrav.garage.core.text.IndianNumber
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.ui.DateField
import com.sankrav.garage.core.ui.DateFieldText
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.FuelGauge
import com.sankrav.garage.core.ui.FuelGaugeText
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PlateSize
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.FUEL_STEPS
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.LocalDate
import java.time.ZoneOffset

/** What surrounds the details form in the current layout. */
internal data class DetailsChrome(
    val showChange: Boolean,
    val onJobBook: () -> Unit,
    val topBar: (@Composable () -> Unit)? = null,
)

/** The selected vehicle, the readings, and Next pinned above the keyboard. */
@Composable
internal fun DetailsPane(
    state: IntakeState,
    actions: IntakeActions,
    chrome: DetailsChrome,
) {
    val draft = state.draft ?: return
    Column(Modifier.fillMaxSize()) {
        chrome.topBar?.invoke()
        Column(
            modifier = Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = Scale.gap, vertical = Scale.sm),
            verticalArrangement = Arrangement.spacedBy(Scale.gap),
        ) {
            Summary(draft, state.unnamed, canChange = chrome.showChange && !state.frozen, onChange = actions::change)
            SubmitNotice(state, actions, chrome.onJobBook)
            if (state.frozen && state.submit != SubmitState.Sending) {
                // A frozen request cannot change: show what it holds rather than a page of disabled fields.
                FrozenReadings(state.form)
            } else {
                CompositionLocalProvider(LocalBusy provides (LocalBusy.current || state.frozen)) {
                    Readings(state, actions)
                }
            }
        }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        val wait = secondsUntil(state.retryAt)
        if (wait > 0L) {
            Text(
                stringResource(R.string.error_retry_after_seconds, wait.toString()),
                Modifier.padding(start = Scale.gap, end = Scale.gap, top = Scale.sm),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        PrimaryButton(
            text = stringResource(if (state.frozen) R.string.intake_retry_open else R.string.intake_next),
            onClick = if (state.frozen) actions::submit else actions::next,
            modifier = Modifier.fillMaxWidth().padding(Scale.gap).testTag(if (state.frozen) "open-job" else "intake-next"),
            enabled = (state.canAdvance || state.canSubmit) && wait == 0L,
            inProgress = state.submit == SubmitState.Sending,
            progressLabel = stringResource(R.string.app_loading),
        )
    }
}

/** The vehicle being booked in: plate first, then who brought it. */
@Composable
internal fun Summary(
    draft: IntakeDraft,
    unnamed: Boolean,
    canChange: Boolean,
    onChange: () -> Unit,
) {
    Surface(Modifier.fillMaxWidth(), shape = Scale.tile, color = MaterialTheme.colorScheme.surfaceContainerLow) {
        Column(Modifier.padding(start = Scale.gap, end = Scale.xs, top = Scale.field, bottom = Scale.field)) {
            FlowRow(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                draft.registrationNumber?.let { PlateBadge(it, size = PlateSize.Large) }
                if (canChange) {
                    TextButton(onClick = onChange, modifier = Modifier.heightIn(min = Scale.target).testTag("change-vehicle")) {
                        Text(stringResource(R.string.intake_change), style = MaterialTheme.typography.labelLarge)
                    }
                }
            }
            draft.makeModel?.let {
                Text(
                    it,
                    Modifier.padding(top = Scale.sm),
                    style = MaterialTheme.typography.bodyLarge,
                    color = MaterialTheme.colorScheme.onSurface,
                )
            }
            val customer = listOfNotNull(draft.customerName, draft.customerPhone?.let(PhoneFormat::group))
            if (unnamed || customer.isNotEmpty()) {
                Text(
                    if (unnamed) stringResource(R.string.intake_earlier_job) else customer.joinToString(SEPARATOR),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

/** An unresolved submission always shows first; the restored-draft notice only when nothing is unresolved. */
@Composable
internal fun SubmitNotice(
    state: IntakeState,
    actions: IntakeActions,
    onJobBook: () -> Unit,
) {
    when (val submit = state.submit) {
        SubmitState.Uncertain -> {
            ToneNotice(Tone.Warning, stringResource(R.string.intake_lost_reply), stringResource(R.string.intake_unconfirmed_title))
        }

        is SubmitState.KeyReused -> {
            ToneNotice(Tone.Danger, stringResource(R.string.error_job_request_key_reused)) {
                NoticeAction(stringResource(R.string.nav_jobs), "key-reused-job-book", onJobBook)
                if (submit.reviewed) {
                    NoticeAction(
                        stringResource(R.string.intake_discard_draft),
                        "key-reused-start-over",
                        actions::startOver,
                    )
                }
            }
        }

        is SubmitState.Unverifiable -> {
            ToneNotice(Tone.Warning, stringResource(R.string.intake_unconfirmed_save), stringResource(R.string.intake_unconfirmed_title)) {
                NoticeAction(stringResource(R.string.nav_jobs), "unverifiable-job-book", onJobBook)
                if (submit.reviewed) {
                    NoticeAction(stringResource(R.string.intake_discard_draft), "unverifiable-start-over", actions::startOver)
                }
            }
        }

        is SubmitState.Failed -> {
            NoticeBanner(textOf(submit.message), Tone.Danger)
        }

        SubmitState.Idle, SubmitState.Sending -> {
            if (state.restored && state.canStartOver) {
                NoticeBanner(
                    message = stringResource(R.string.intake_draft_restored),
                    tone = Tone.Info,
                    actionLabel = stringResource(R.string.intake_discard_draft),
                    onAction = actions::startOver,
                )
            }
        }
    }
}

@Composable
private fun ToneNotice(
    tone: Tone,
    body: String,
    title: String? = null,
    actions: @Composable () -> Unit = {},
) {
    val colors = toneColors(tone)
    Surface(
        modifier = Modifier.fillMaxWidth().semantics { liveRegion = LiveRegionMode.Polite }.testTag("submit-notice"),
        shape = Scale.corner,
        color = colors.container,
        contentColor = colors.content,
    ) {
        Column(Modifier.padding(start = Scale.gap, end = Scale.xs, top = Scale.field, bottom = Scale.xs)) {
            if (title != null) Text(title, style = MaterialTheme.typography.titleSmall, color = colors.content)
            Text(
                body,
                Modifier.padding(end = Scale.field, bottom = Scale.sm),
                style = MaterialTheme.typography.bodyMedium,
                color = colors.content,
            )
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.xs)) { actions() }
        }
    }
}

@Composable
private fun NoticeAction(
    label: String,
    tag: String,
    onClick: () -> Unit,
) {
    TextButton(onClick = onClick, modifier = Modifier.heightIn(min = Scale.target).testTag(tag)) {
        Text(label, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurface)
    }
}

@Composable
private fun Readings(
    state: IntakeState,
    actions: IntakeActions,
) {
    val form = state.form
    GarageTextField(
        value = form.odometer,
        onValueChange = actions::setOdometer,
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_odometer),
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Next),
            ),
        modifier = Modifier.testTag("odometer"),
    )
    state.odometerBelowLast?.let { last ->
        NoticeBanner(stringResource(R.string.intake_odometer_warning, IndianNumber.group(last.toLong())), Tone.Warning)
    }
    FuelGauge(level = form.fuel, onLevelChange = actions::setFuel, text = fuelText(), modifier = Modifier.testTag("fuel"))
    IntakeText.entries.forEach { field -> IntakeTextField(field, form, actions) }
    DateField(
        date = form.handover,
        onDateChange = actions::setHandover,
        text =
            DateFieldText(
                label = stringResource(R.string.intake_expected_handover),
                confirm = stringResource(R.string.done),
                dismiss = stringResource(R.string.intake_cancel),
                clear = stringResource(R.string.intake_fuel_clear),
            ),
        modifier = Modifier.testTag("handover"),
        selectableDates = remember { FromToday },
    )
}

@Composable
private fun IntakeTextField(
    field: IntakeText,
    form: IntakeForm,
    actions: IntakeActions,
) {
    GarageTextField(
        value = form.text(field),
        onValueChange = { actions.setText(field, it) },
        spec =
            FieldSpec(
                label = stringResource(textLabel(field)),
                error =
                    if (form.tooLong(
                            field,
                        )
                    ) {
                        stringResource(R.string.validation_too_long, IndianNumber.group(IntakeForm.MAX_TEXT.toLong()))
                    } else {
                        null
                    },
                maxLength = IntakeForm.MAX_TEXT,
                keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                lines = TEXT_LINES,
            ),
        modifier = Modifier.testTag("intake-" + field.name),
    )
}

@Composable
private fun fuelText(): FuelGaugeText {
    val labels = (0..FUEL_STEPS).map { textOf(FuelText.label(it)) }
    val none = stringResource(R.string.jobs_detail_not_recorded)
    return FuelGaugeText(
        title = stringResource(R.string.intake_fuel),
        clear = stringResource(R.string.intake_fuel_clear),
        describe = { level -> level?.let { labels.getOrNull(it) } ?: none },
    )
}

@Composable
private fun FrozenReadings(form: IntakeForm) {
    val readings = recordedReadings(form, LocalConfiguration.current.locales[0])
    val secondary = MaterialTheme.colorScheme.onSurfaceVariant
    readings.recorded.forEach { (label, value) ->
        Column(Modifier.fillMaxWidth().semantics(mergeDescendants = true) {}) {
            Text(stringResource(label), style = MaterialTheme.typography.labelLarge, color = secondary)
            Text(textOf(value), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
        }
    }
    if (readings.blank.isNotEmpty()) {
        val fields = readings.blank.map { stringResource(it) }.joinToString(", ")
        Text(stringResource(R.string.jobs_detail_not_recorded_list, fields), style = MaterialTheme.typography.bodyMedium, color = secondary)
    }
}

/** Handover cannot be promised for a day that has passed. */
private object FromToday : SelectableDates {
    override fun isSelectableDate(utcTimeMillis: Long): Boolean =
        !java.time.Instant
            .ofEpochMilli(utcTimeMillis)
            .atZone(ZoneOffset.UTC)
            .toLocalDate()
            .isBefore(LocalDate.now())

    override fun isSelectableYear(year: Int): Boolean = year >= LocalDate.now().year
}

private const val TEXT_LINES = 3
private const val SEPARATOR = " · "

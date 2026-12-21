package com.sankrav.garage.features.workshop

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.autofill.ContentType
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentType
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.core.ui.textOf
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** Screen 5: a signed-in person with no workshop creates one and becomes its owner. [epoch] is the setup state's. */
@Composable
internal fun WorkshopSetupRoute(
    model: WorkshopModel,
    epoch: Long,
    onPreferences: () -> Unit,
    onSignOut: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    val form = model.form
    val error = { field: SetupField -> state.fieldErrors[field] }
    CompositionLocalProvider(LocalBusy provides state.busy) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            Column(
                modifier =
                    Modifier
                        .widthIn(max = Scale.form)
                        .fillMaxWidth()
                        .imePadding()
                        .verticalScroll(rememberScrollState())
                        .padding(horizontal = Scale.gap, vertical = Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.field),
            ) {
                AccountBar(onPreferences, onSignOut)
                TaskTitle(stringResource(R.string.workshop_setup_title), stringResource(R.string.workshop_setup_subtitle))
                if (model.needsVerification) NoticeBanner(stringResource(R.string.sso_second_info), Tone.Info)
                SetupNotice(state)
                state.error?.let { NoticeBanner(textOf(it), Tone.Danger) }
                DetailField(
                    value = form.name,
                    onValueChange = { form.name = it },
                    label = R.string.workshop_name,
                    error = error(SetupField.Name)?.let { textOf(it) },
                    enabled = !state.frozen && !state.retry,
                )
                DetailField(
                    value = form.phone,
                    onValueChange = { form.phone = it },
                    label = R.string.workshop_phone,
                    error = error(SetupField.Phone)?.let { textOf(it) },
                    enabled = !state.frozen && !state.retry,
                    keyboard = KeyboardOptions(keyboardType = KeyboardType.Phone, imeAction = ImeAction.Next),
                )
                GarageTextField(
                    value = form.address,
                    onValueChange = { form.address = it },
                    spec =
                        FieldSpec(
                            label = stringResource(R.string.workshop_address),
                            error = error(SetupField.Address)?.let { textOf(it) },
                            keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                            lines = ADDRESS_LINES,
                            enabled = !state.frozen && !state.retry,
                        ),
                    modifier = Modifier.semantics { contentType = ContentType.AddressStreet },
                )
                SetupAction(state, onCreate = { model.create(epoch) }, onCheckAgain = { model.checkAgain(epoch) })
            }
        }
    }
}

@Composable
private fun DetailField(
    value: String,
    onValueChange: (String) -> Unit,
    label: Int,
    error: String?,
    enabled: Boolean,
    keyboard: KeyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words, imeAction = ImeAction.Next),
) {
    GarageTextField(value, onValueChange, FieldSpec(label = stringResource(label), error = error, keyboard = keyboard, enabled = enabled))
}

/** Says plainly where an unconfirmed create stands; nothing while the form is simply being filled in. */
@Composable
private fun SetupNotice(state: WorkshopUiState) {
    val (text, tone) =
        when (state.outcome) {
            SetupOutcome.Editing -> return
            SetupOutcome.Checking -> R.string.workshop_checking to Tone.Info
            SetupOutcome.Unconfirmed -> R.string.workshop_unconfirmed to Tone.Warning
            SetupOutcome.NotFound -> R.string.workshop_not_found to Tone.Warning
        }
    NoticeBanner(stringResource(text), tone, Modifier.testTag("setup-outcome"))
}

/**
 * One filled action: Create, held by a server cooldown with its countdown, or only Check again while the outcome of an
 * earlier create is unknown.
 */
@Composable
private fun SetupAction(
    state: WorkshopUiState,
    onCreate: () -> Unit,
    onCheckAgain: () -> Unit,
) {
    val checking = state.outcome == SetupOutcome.Checking
    if (state.outcome == SetupOutcome.Unconfirmed || checking) {
        PrimaryButton(
            text = stringResource(R.string.workshop_check_again),
            onClick = onCheckAgain,
            modifier = Modifier.fillMaxWidth().testTag("check-again"),
            inProgress = checking,
            progressLabel = stringResource(R.string.workshop_checking),
        )
        return
    }
    val seconds = secondsUntil(state.cooldownUntil)
    PrimaryButton(
        text = stringResource(if (state.retry) R.string.app_retry else R.string.workshop_create_button),
        onClick = onCreate,
        modifier = Modifier.fillMaxWidth().testTag("create-workshop"),
        enabled = seconds == 0L,
        inProgress = state.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
    if (seconds > 0L) {
        Text(
            text = stringResource(R.string.error_retry_after_seconds, seconds.toString()),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

private const val ADDRESS_LINES = 3

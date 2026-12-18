package com.sankrav.garage.features.intake

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.Scale

@Composable
internal fun IntakeFinishPane(
    state: IntakeState,
    actions: IntakeActions,
    navigation: IntakeNavigation,
    photos: @Composable (String, () -> Unit) -> Unit,
) {
    val draft = state.draft ?: return
    Column(Modifier.fillMaxSize()) {
        if (state.step == IntakeStep.Photos) {
            IntakeTopBar(R.string.jobs_detail_tabs_photos, false, navigation.onBack)
            Box(Modifier.weight(1f)) { photos(draft.photoTarget, actions::next) }
            return@Column
        }
        IntakeTopBar(R.string.intake_rough_estimate, false, navigation.onBack)
        val amount = state.form.estimate
        val invalid = amount.isNotEmpty() && state.form.amount == null
        Column(
            Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(Scale.gap),
            verticalArrangement = Arrangement.spacedBy(Scale.gap),
        ) {
            Summary(draft, state.unnamed, false, actions::change)
            SubmitNotice(state, actions, navigation.onJobBook)
            GarageTextField(
                value = amount,
                onValueChange = actions::setEstimate,
                spec =
                    FieldSpec(
                        label = stringResource(R.string.intake_rough_estimate) + " (₹)",
                        supporting = stringResource(R.string.intake_estimate_hint),
                        error = if (invalid) stringResource(R.string.error_line_invalid_price) else null,
                        keyboard = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                        enabled = !state.frozen,
                    ),
                modifier = Modifier.testTag("rough-estimate"),
            )
            retryCountdown(state.retryAt)
        }
        PrimaryButton(
            text = stringResource(R.string.intake_open_job),
            onClick = actions::submit,
            modifier = Modifier.fillMaxWidth().padding(Scale.gap).testTag("open-job"),
            enabled = state.canSubmit,
            inProgress = state.submit == SubmitState.Sending,
            progressLabel = stringResource(R.string.app_loading),
        )
    }
}

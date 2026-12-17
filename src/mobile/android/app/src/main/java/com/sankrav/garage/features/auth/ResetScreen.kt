package com.sankrav.garage.features.auth

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.theme.Tone

/** Screen 3, step 1. The reply never says whether an account exists. */
@Composable
internal fun ResetRequestForm(
    model: AuthModel,
    state: AuthUiState,
) {
    val form = model.form
    StepTitle(stringResource(R.string.auth_reset_title), stringResource(R.string.auth_reset_subtitle))
    state.error?.let { Notice(it, Tone.Danger) }
    EmailField(form.email, { form.email = it }, fieldError(state, AuthField.Email))
    SubmitButton(
        text = stringResource(R.string.auth_send_reset_code),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.ResetRequest],
        onClick = model::requestReset,
        tag = "send-reset",
    )
    LinkButton(stringResource(R.string.auth_sign_in_link), model::back)
}

/** Screen 3, step 2: the emailed code and a new password. Success returns to Sign In with a confirmation. */
@Composable
internal fun ResetConfirmForm(
    model: AuthModel,
    state: AuthUiState,
) {
    val form = model.form
    StepTitle(stringResource(R.string.auth_reset_title), state.targetEmail.ifBlank { null })
    state.notice?.let { Notice(it, Tone.Info) }
    state.error?.let { Notice(it, Tone.Danger) }
    CodeField(form.code, { form.code = it }, fieldError(state, AuthField.Code))
    NewPasswordField(form.password, { form.password = it }, fieldError(state, AuthField.Password), model::confirmReset)
    SubmitButton(
        text = stringResource(R.string.auth_confirm_reset),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.ResetConfirm],
        onClick = model::confirmReset,
        tag = "confirm-reset",
    )
    LinkButton(
        text = stringResource(R.string.auth_resend_code),
        onClick = model::requestReset,
        cooldown = state.cooldowns[AuthAction.ResetRequest],
    )
}

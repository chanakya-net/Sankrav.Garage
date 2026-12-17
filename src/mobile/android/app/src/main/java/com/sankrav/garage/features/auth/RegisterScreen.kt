package com.sankrav.garage.features.auth

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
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
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** Screen 2, step 1: create an owner account. The password is set only when the email is verified. */
@Composable
internal fun RegisterForm(
    model: AuthModel,
    state: AuthUiState,
) {
    val form = model.form
    StepTitle(stringResource(R.string.auth_sign_up_title), stringResource(R.string.auth_sign_up_subtitle))
    state.error?.let { Notice(it, Tone.Danger) }
    NameField(form.displayName, { form.displayName = it }, fieldError(state, AuthField.DisplayName))
    EmailField(form.email, { form.email = it }, fieldError(state, AuthField.Email))
    GarageTextField(
        value = form.phone,
        onValueChange = { form.phone = it },
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_phone),
                error = fieldError(state, AuthField.Phone),
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Phone, imeAction = ImeAction.Done),
                onImeAction = model::register,
            ),
        modifier = Modifier.semantics { contentType = ContentType.PhoneNumber },
    )
    SubmitButton(
        text = stringResource(R.string.auth_sign_up_button),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.Register],
        onClick = model::register,
        tag = "register",
    )
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = stringResource(R.string.auth_have_account),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        LinkButton(stringResource(R.string.auth_sign_in_link), model::back)
    }
}

/**
 * Screen 2, step 2: the 6-digit code and the new password for [AuthUiState.targetEmail], which comes from
 * registration or from a sign-in that reported an unverified email.
 */
@Composable
internal fun VerifyForm(
    model: AuthModel,
    state: AuthUiState,
) {
    val form = model.form
    StepTitle(stringResource(R.string.auth_verify_title), state.targetEmail.ifBlank { null })
    state.notice?.let { Notice(it, Tone.Info) }
    state.error?.let { Notice(it, Tone.Danger) }
    CodeField(form.code, { form.code = it }, fieldError(state, AuthField.Code))
    NewPasswordField(form.password, { form.password = it }, fieldError(state, AuthField.Password), model::verify)
    SwitchRow(stringResource(R.string.auth_remember_me), state.remember, model::setRemember)
    SubmitButton(
        text = stringResource(R.string.auth_verify_button),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.Verify],
        onClick = model::verify,
        tag = "verify",
    )
    LinkButton(
        text = stringResource(R.string.auth_resend_code),
        onClick = model::resendVerification,
        cooldown = state.cooldowns[AuthAction.Resend],
    )
}

@Composable
internal fun NameField(
    value: String,
    onValueChange: (String) -> Unit,
    error: String?,
) {
    GarageTextField(
        value = value,
        onValueChange = onValueChange,
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_display_name),
                error = error,
                keyboard = KeyboardOptions(capitalization = KeyboardCapitalization.Words, imeAction = ImeAction.Next),
            ),
        modifier = Modifier.semantics { contentType = ContentType.PersonFullName },
    )
}

@Composable
internal fun CodeField(
    value: String,
    onValueChange: (String) -> Unit,
    error: String?,
) {
    GarageTextField(
        value = value,
        onValueChange = { typed -> onValueChange(typed.filter(Char::isDigit).take(AuthRules.CODE_LENGTH)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_code),
                error = error,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.NumberPassword, imeAction = ImeAction.Next),
            ),
        modifier = Modifier.testTag("code").semantics { contentType = ContentType.SmsOtpCode },
    )
}

@Composable
internal fun NewPasswordField(
    value: String,
    onValueChange: (String) -> Unit,
    error: String?,
    onDone: () -> Unit,
) {
    GarageTextField(
        value = value,
        onValueChange = onValueChange,
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_new_password),
                error = error,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done),
                onImeAction = onDone,
                secret = secretToggle(),
            ),
        modifier = Modifier.testTag("password").semantics { contentType = ContentType.NewPassword },
    )
}

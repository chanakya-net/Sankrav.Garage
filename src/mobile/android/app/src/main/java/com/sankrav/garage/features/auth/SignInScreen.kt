package com.sankrav.garage.features.auth

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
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
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.SecretToggle
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** Screen 1. The email starts blank on every shared-phone session and is never prefilled from another session. */
@Composable
internal fun SignInForm(
    model: AuthModel,
    state: AuthUiState,
    reason: SignedOutReason,
) {
    val form = model.form
    StepTitle(stringResource(R.string.sign_in_title), stringResource(R.string.sign_in_subtitle))
    SignInNotices(model, state, reason)
    EmailField(form.email, { form.email = it }, fieldError(state, AuthField.Email))
    GarageTextField(
        value = form.password,
        onValueChange = { form.password = it },
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_password),
                error = fieldError(state, AuthField.Password),
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done),
                onImeAction = model::signIn,
                secret = secretToggle(),
            ),
        modifier = Modifier.testTag("password").semantics { contentType = ContentType.Password },
    )
    SwitchRow(stringResource(R.string.auth_remember_me), state.remember, model::setRemember)
    SubmitButton(
        text = stringResource(R.string.auth_sign_in_button),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.SignIn],
        onClick = model::signIn,
        tag = "sign-in",
    )
    Column {
        LinkButton(stringResource(R.string.auth_forgot_password), { model.show(AuthStep.ResetRequest) })
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(Scale.sm),
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = stringResource(R.string.auth_no_account),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            LinkButton(stringResource(R.string.auth_create_account_link), { model.show(AuthStep.Register) })
        }
        LinkButton(stringResource(R.string.invitation_token_label), { model.show(AuthStep.Invitation) })
    }
}

@Composable
private fun SignInNotices(
    model: AuthModel,
    state: AuthUiState,
    reason: SignedOutReason,
) {
    val invitation = state.invitation
    Column(verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
        state.notice?.let { Notice(it, Tone.Success) }
        val ended = reasonText(reason)
        if (ended != null && state.error == null && state.notice == null) Notice(ended, Tone.Warning)
        if (invitation != null && invitation.status != InvitationStatus.Expired) {
            Notice(
                text = TextValue.Resource(R.string.auth_sign_in_to_accept),
                tone = Tone.Info,
                actionLabel = stringResource(R.string.invitation_not_now),
                onAction = model::dismissInvitation,
            )
        }
        state.error?.let { error ->
            if (state.unverified) {
                Notice(error, Tone.Danger, stringResource(R.string.auth_verify_email_action), model::verifyUnverified)
            } else {
                Notice(error, Tone.Danger)
            }
        }
    }
}

private fun reasonText(reason: SignedOutReason): TextValue? =
    when (reason) {
        SignedOutReason.None -> null
        SignedOutReason.Expired, SignedOutReason.Uncertain -> TextValue.Resource(R.string.error_session_expired)
        SignedOutReason.SwitchDenied -> TextValue.Resource(R.string.workshop_switch_failed)
        SignedOutReason.NotSaved -> TextValue.Resource(R.string.auth_session_not_saved)
    }

@Composable
internal fun EmailField(
    value: String,
    onValueChange: (String) -> Unit,
    error: String?,
) {
    GarageTextField(
        value = value,
        onValueChange = onValueChange,
        spec =
            FieldSpec(
                label = stringResource(R.string.auth_email),
                error = error,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Email, imeAction = ImeAction.Next),
            ),
        modifier = Modifier.testTag("email").semantics { contentType = ContentType.Username + ContentType.EmailAddress },
    )
}

@Composable
internal fun secretToggle() = SecretToggle(stringResource(R.string.auth_show_password), stringResource(R.string.auth_hide_password))

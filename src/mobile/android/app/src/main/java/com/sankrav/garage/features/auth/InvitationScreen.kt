package com.sankrav.garage.features.auth

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.theme.Tone

/**
 * Screen 4 while signed out: paste a link when none arrived, then join as a new account. An existing account is sent
 * to Sign In with the token kept in memory; the invitation resumes there before setup or the job book.
 */
@Composable
internal fun InvitationForm(
    model: AuthModel,
    state: AuthUiState,
) {
    val form = model.form
    val invitation = state.invitation
    StepTitle(stringResource(R.string.auth_accept_title), stringResource(R.string.auth_accept_subtitle))
    if (invitation?.status == InvitationStatus.Expired) return ExpiredInvitation(model)
    state.error?.let { error ->
        if (invitation?.status == InvitationStatus.SignInRequired) {
            Notice(error, Tone.Danger, stringResource(R.string.auth_sign_in_to_accept), model::signInForInvitation)
        } else {
            Notice(error, Tone.Danger)
        }
    }
    if (invitation == null) {
        GarageTextField(
            value = form.link,
            onValueChange = { form.link = it },
            spec =
                FieldSpec(
                    label = stringResource(R.string.invitation_token_label),
                    supporting = stringResource(R.string.invitation_paste_hint),
                    error = fieldError(state, AuthField.Link),
                    keyboard = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Next),
                ),
            modifier = Modifier.testTag("invitation-link"),
        )
    }
    NameField(form.displayName, { form.displayName = it }, fieldError(state, AuthField.DisplayName))
    NewPasswordField(form.password, { form.password = it }, fieldError(state, AuthField.Password)) { model.accept(signedIn = false) }
    SwitchRow(stringResource(R.string.auth_remember_me), state.remember, model::setRemember)
    SubmitButton(
        text = stringResource(R.string.auth_accept_button),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.Accept],
        onClick = { model.accept(signedIn = false) },
        tag = "accept-invitation",
    )
    Column {
        LinkButton(stringResource(R.string.auth_sign_in_to_accept), model::signInForInvitation)
        LinkButton(stringResource(R.string.invitation_not_now), model::dismissInvitation)
    }
}

/** Screen 4 while signed in: one confirmation, then the returned session replaces the current one. */
@Composable
internal fun InvitationJoin(
    model: AuthModel,
    state: AuthUiState,
    onSignOut: () -> Unit,
) {
    val invitation = state.invitation ?: return
    StepTitle(stringResource(R.string.auth_accept_title), stringResource(R.string.auth_accept_subtitle))
    when (invitation.status) {
        InvitationStatus.Expired -> {
            return ExpiredInvitation(model)
        }

        InvitationStatus.EmailMismatch -> {
            Notice(
                text = TextValue.Resource(R.string.error_invitation_email_mismatch),
                tone = Tone.Danger,
                actionLabel = stringResource(R.string.app_sign_out),
                onAction = onSignOut,
            )
            LinkButton(stringResource(R.string.invitation_not_now), model::dismissInvitation)
            return
        }

        InvitationStatus.Ready, InvitationStatus.SignInRequired -> {
            state.error?.let { Notice(it, Tone.Danger) }
        }
    }
    SubmitButton(
        text = stringResource(R.string.auth_accept_button),
        busy = state.busy,
        cooldown = state.cooldowns[AuthAction.Accept],
        onClick = { model.accept(signedIn = true) },
        tag = "accept-invitation",
    )
    LinkButton(stringResource(R.string.invitation_not_now), model::dismissInvitation)
}

@Composable
private fun ExpiredInvitation(model: AuthModel) {
    Notice(TextValue.Resource(R.string.error_invitation_invalid_or_expired), Tone.Danger)
    Text(
        text = stringResource(R.string.auth_invite_expired_help),
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
    LinkButton(stringResource(R.string.app_close), model::dismissInvitation)
}

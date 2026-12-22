package com.sankrav.garage.features.auth

import android.content.ActivityNotFoundException
import androidx.browser.customtabs.CustomTabsIntent
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.core.net.toUri
import com.sankrav.garage.R
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.theme.Tone
import kotlinx.coroutines.launch

@Composable
internal fun SignInForm(
    model: AuthModel,
    state: AuthUiState,
    reason: SignedOutReason,
) {
    val second = state.message == R.string.sso_second
    StepTitle(stringResource(R.string.sign_in_title))
    val notice = state.message ?: reasonText(reason)
    if (notice != null) Notice(TextValue.Resource(notice), Tone.Warning)
    if (second) Notice(TextValue.Resource(R.string.sso_second_info), Tone.Info)
    if (state.message == R.string.sso_email) PortalButton(model)
    SubmitButton(
        text = stringResource(if (second) R.string.sso_next else R.string.sso_continue),
        busy = state.busy,
        cooldown = state.retryAt,
        onClick = { model.start() },
        tag = "sign-in",
    )
    PortalButton(model, devices = true)
}

@Composable
internal fun PortalButton(
    model: AuthModel,
    devices: Boolean = false,
) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val path =
        when {
            devices -> "/Account/Devices"
            else -> "/Account/PersonalDetails"
        }
    val unavailable = {
        android.widget.Toast
            .makeText(context, R.string.sso_unavailable, android.widget.Toast.LENGTH_SHORT)
            .show()
    }
    TextButton(onClick = {
        scope.launch {
            try {
                CustomTabsIntent.Builder().build().launchUrl(context, (model.portal() + path).toUri())
            } catch (_: ActivityNotFoundException) {
                unavailable()
            } catch (_: GarageFailure) {
                unavailable()
            }
        }
    }) {
        Text(stringResource(if (devices) R.string.sso_everywhere else R.string.sso_manage))
    }
}

private fun reasonText(reason: SignedOutReason): Int? =
    when (reason) {
        SignedOutReason.None -> null
        SignedOutReason.Expired, SignedOutReason.Uncertain -> R.string.error_session_expired
        SignedOutReason.SwitchDenied -> R.string.workshop_switch_failed
        SignedOutReason.NotSaved -> R.string.auth_session_not_saved
    }

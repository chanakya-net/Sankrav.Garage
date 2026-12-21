package com.sankrav.garage.features.auth

import android.content.ActivityNotFoundException
import androidx.browser.customtabs.CustomTabsIntent
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.core.net.toUri
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.theme.Tone
import kotlinx.coroutines.launch

@Composable
internal fun SignInForm(
    model: AuthModel,
    state: AuthUiState,
    reason: SignedOutReason,
) {
    val pending by model.pendingLogout.collectAsStateWithLifecycle()
    val second = state.message == R.string.sso_second
    StepTitle(stringResource(R.string.sign_in_title), stringResource(R.string.sign_in_subtitle))
    if (pending) Notice(TextValue.Resource(R.string.sso_pending), Tone.Info)
    val notice = state.message ?: reasonText(reason)
    if (notice != null) Notice(TextValue.Resource(notice), Tone.Warning)
    if (second) Notice(TextValue.Resource(R.string.sso_second_info), Tone.Info)
    if (second || state.message == R.string.sso_email) {
        PortalButton(model, security = second)
    }
    SharedPhoneSetting(state.shared, model::setShared)
    if (state.shared) Notice(TextValue.Resource(R.string.sso_shared_info), Tone.Info)
    SubmitButton(
        text = stringResource(if (second) R.string.sso_next else R.string.sso_continue),
        busy = state.busy,
        cooldown = state.retryAt,
        onClick = { model.start(second) },
        tag = "sign-in",
    )
    PortalButton(model, devices = true)
}

@Composable
private fun SharedPhoneSetting(
    shared: Boolean,
    change: (Boolean) -> Unit,
) {
    var confirm by rememberSaveable { mutableStateOf(false) }
    SwitchRow(
        stringResource(R.string.sso_shared),
        shared,
        { if (it) confirm = true else change(false) },
        Modifier.testTag("shared-phone"),
    )
    if (confirm) {
        AlertDialog(
            onDismissRequest = { confirm = false },
            title = { Text(stringResource(R.string.sso_shared)) },
            text = { Text(stringResource(R.string.sso_shared_confirm)) },
            confirmButton = {
                TextButton(onClick = {
                    confirm = false
                    change(true)
                }, modifier = Modifier.testTag("confirm-shared")) { Text(stringResource(R.string.sso_next)) }
            },
            dismissButton = {
                TextButton(onClick = { confirm = false }) { Text(stringResource(R.string.staff_cancel)) }
            },
        )
    }
}

@Composable
internal fun PortalButton(
    model: AuthModel,
    security: Boolean = false,
    devices: Boolean = false,
) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val path =
        when {
            security -> "/Account/Security"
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

@Composable
internal fun SecondFactorDialog(
    model: AuthModel,
    dismiss: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    AlertDialog(
        onDismissRequest = dismiss,
        title = { Text(stringResource(R.string.sso_second)) },
        text = {
            Column {
                Text(stringResource(R.string.sso_second_info))
                PortalButton(model, security = true)
                state.message?.let { Text(stringResource(it)) }
            }
        },
        confirmButton = {
            TextButton(
                onClick = { model.start(forceFresh = true) },
                enabled = !state.busy,
            ) { Text(stringResource(R.string.sso_next)) }
        },
        dismissButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.back)) } },
    )
}

private fun reasonText(reason: SignedOutReason): Int? =
    when (reason) {
        SignedOutReason.None -> null
        SignedOutReason.Expired, SignedOutReason.Uncertain -> R.string.error_session_expired
        SignedOutReason.SwitchDenied -> R.string.workshop_switch_failed
        SignedOutReason.NotSaved -> R.string.auth_session_not_saved
    }

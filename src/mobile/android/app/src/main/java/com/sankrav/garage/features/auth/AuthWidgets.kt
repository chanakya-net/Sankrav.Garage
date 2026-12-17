package com.sankrav.garage.features.auth

import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.core.ui.textOf
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant

/** The app name with Preferences, reachable before sign-in. The brand mark shows here only without a companion pane. */
@Composable
internal fun AuthHeader(
    compact: Boolean,
    onPreferences: () -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth().heightIn(min = Scale.target),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        if (compact) Image(painterResource(R.drawable.brand_symbol), null, Modifier.size(Scale.symbol))
        Text(
            text = stringResource(R.string.app_name),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurface,
        )
        IconButton(onClick = onPreferences, modifier = Modifier.size(Scale.target).testTag("preferences")) {
            Icon(painterResource(R.drawable.preferences), stringResource(R.string.preferences))
        }
    }
}

/** The step title, a heading for screen readers, with one optional line of context. */
@Composable
internal fun StepTitle(
    title: String,
    supporting: String? = null,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(
            text = title,
            modifier = Modifier.semantics { heading() },
            style = MaterialTheme.typography.headlineSmall,
            color = MaterialTheme.colorScheme.onSurface,
        )
        if (supporting != null) {
            Text(supporting, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/**
 * The one filled action of a step. While a server cooldown or resend timer runs it stays disabled and says how many
 * seconds remain, so nobody keeps tapping into a rate limit.
 */
@Composable
internal fun SubmitButton(
    text: String,
    busy: Boolean,
    cooldown: Instant?,
    onClick: () -> Unit,
    tag: String,
) {
    val seconds = secondsUntil(cooldown)
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        PrimaryButton(
            text = text,
            onClick = onClick,
            modifier = Modifier.fillMaxWidth().testTag(tag),
            enabled = seconds == 0L,
            inProgress = busy,
            progressLabel = stringResource(R.string.app_loading),
        )
        if (seconds > 0L) Countdown(seconds)
    }
}

/** A quiet text action, such as Resend code, that also honours a cooldown. */
@Composable
internal fun LinkButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    cooldown: Instant? = null,
) {
    val seconds = secondsUntil(cooldown)
    Column(modifier) {
        TextButton(
            onClick = onClick,
            modifier = Modifier.heightIn(min = Scale.target),
            enabled = seconds == 0L && !LocalBusy.current,
            contentPadding = PaddingValues(end = Scale.sm),
        ) {
            Text(text, style = MaterialTheme.typography.labelLarge)
        }
        if (seconds > 0L) Countdown(seconds)
    }
}

@Composable
private fun Countdown(seconds: Long) {
    Text(
        text = stringResource(R.string.error_retry_after_seconds, seconds.toString()),
        modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
        style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

/** A failure or informational message at the top of a form, with an optional recovery action. */
@Composable
internal fun Notice(
    text: TextValue,
    tone: Tone,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
) {
    NoticeBanner(message = textOf(text), tone = tone, actionLabel = actionLabel, onAction = onAction)
}

@Composable
internal fun fieldError(
    state: AuthUiState,
    field: AuthField,
): String? = state.fieldErrors[field]?.let { textOf(it) }

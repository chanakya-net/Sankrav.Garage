package com.sankrav.garage.features.auth

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.core.ui.textOf
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant

/** The app name with Preferences, reachable before sign-in. The small brand mark shows when no hero emblem is visible. */
@Composable
internal fun AuthHeader(
    showBrand: Boolean,
    onPreferences: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Row(
        modifier = Modifier.fillMaxWidth().heightIn(min = Scale.target),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        if (showBrand) {
            Image(
                painter = painterResource(R.drawable.brand_symbol),
                contentDescription = null,
                modifier = Modifier.size(Scale.avatar).clip(Scale.corner),
            )
        }
        Text(
            text = stringResource(R.string.app_name),
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleMedium,
            color = scheme.onSurface,
        )
        Surface(
            onClick = onPreferences,
            modifier = Modifier.size(Scale.target).testTag("preferences"),
            shape = Scale.pill,
            color = scheme.surfaceContainerLowest,
            contentColor = scheme.onSurface,
            border = BorderStroke(Scale.stroke, scheme.outlineVariant),
        ) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Icon(
                    painter = painterResource(R.drawable.preferences),
                    contentDescription = stringResource(R.string.preferences),
                    modifier = Modifier.size(Scale.icon),
                )
            }
        }
    }
}

/** The step title, a heading for screen readers. */
@Composable
internal fun StepTitle(title: String) {
    Text(
        text = title,
        modifier = Modifier.semantics { heading() },
        style = MaterialTheme.typography.titleLarge,
        color = MaterialTheme.colorScheme.onSurface,
    )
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

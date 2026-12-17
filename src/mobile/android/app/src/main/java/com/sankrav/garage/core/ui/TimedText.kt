package com.sankrav.garage.core.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.delay
import java.time.Duration
import java.time.Instant

/** Renders [value]: a compiled string with its arguments, or workshop data exactly as recorded. */
@Composable
@ReadOnlyComposable
internal fun textOf(value: TextValue): String =
    when (value) {
        is TextValue.Resource -> stringResource(value.id, *value.args.toTypedArray())
        is TextValue.Literal -> value.text
    }

/**
 * Whole seconds until [until], ticking once a second and reaching 0 when it passes or is null. Use it to disable a
 * submit until a server cooldown (Retry-After) or a resend timer ends.
 */
@Composable
internal fun secondsUntil(until: Instant?): Long {
    val seconds by produceState(remaining(until), until) {
        while (true) {
            value = remaining(until)
            if (value == 0L) break
            delay(TICK_MS)
        }
    }
    return seconds
}

private fun remaining(until: Instant?): Long {
    if (until == null) return 0L
    val left = Duration.between(Instant.now(), until)
    return if (left.isNegative || left.isZero) 0L else (left.toMillis() + MILLIS - 1) / MILLIS
}

private const val TICK_MS = 1_000L
private const val MILLIS = 1_000L

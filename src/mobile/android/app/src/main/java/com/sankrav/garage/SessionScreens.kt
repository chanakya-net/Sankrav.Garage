package com.sankrav.garage

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.text.IndianNumber
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.core.ui.textOf
import com.sankrav.garage.theme.Scale
import kotlinx.coroutines.delay
import java.text.NumberFormat
import java.time.Duration
import java.time.Instant
import java.util.Locale

/**
 * The session is locked: switching, signing out, local cleanup that failed, or a restore the server could not take
 * yet. Nothing of a workshop shows. Retry stays disabled until the server's Retry-After time.
 */
@Composable
internal fun LockedContent(
    locked: SessionState.Locked,
    retrying: Boolean,
    onAction: (ShellAction) -> Unit,
) {
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Column(
            modifier =
                Modifier
                    .widthIn(max = Scale.form)
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(Scale.gutter)
                    .semantics { liveRegion = LiveRegionMode.Polite },
            verticalArrangement = Arrangement.spacedBy(Scale.gap),
        ) {
            when (locked.reason) {
                LockReason.Switching -> {
                    Progress(stringResource(R.string.workshop_switching))
                }

                LockReason.SigningOut -> {
                    Progress(stringResource(R.string.app_loading))
                }

                LockReason.LogoutIncomplete -> {
                    RetryPanel(stringResource(R.string.sign_out_incomplete), null, retrying, onAction)
                }

                LockReason.Unavailable -> {
                    LaunchedEffect(locked, retrying) {
                        if (!retrying) {
                            val deadline = locked.retryAt ?: Instant.now().plusSeconds(10)
                            delay(Duration.between(Instant.now(), deadline).toMillis().coerceAtLeast(1_000))
                            onAction(ShellAction.Retry)
                        }
                    }
                    RetryPanel(stringResource(R.string.sso_paused), locked, retrying, onAction)
                }
            }
        }
    }
}

@Composable
private fun Progress(text: String) {
    Text(text, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onSurface)
    LinearProgressIndicator(Modifier.fillMaxWidth())
}

@Composable
private fun RetryPanel(
    title: String,
    locked: SessionState.Locked?,
    retrying: Boolean,
    onAction: (ShellAction) -> Unit,
) {
    val seconds = secondsUntil(locked?.retryAt)
    Text(
        text = title,
        modifier = Modifier.semantics { heading() },
        style = MaterialTheme.typography.titleMedium,
        color = MaterialTheme.colorScheme.onSurface,
    )
    if (seconds > 0L) {
        Text(
            text = stringResource(R.string.error_retry_after_seconds, localizedCount(seconds)),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
    FilledTonalButton(
        onClick = { onAction(ShellAction.Retry) },
        modifier = Modifier.heightIn(min = Scale.control).testTag("retry"),
        enabled = seconds == 0L && !retrying,
    ) {
        Text(stringResource(R.string.app_retry), style = MaterialTheme.typography.labelLarge)
    }
}

/**
 * Sign-out confirmation with what this phone still holds for the outgoing account across every workshop: queued
 * uploads, retained job requests and editable drafts that will be deleted. Unknown counts still warn about drafts.
 */
@Composable
internal fun SignOutDialog(
    prompt: SignOutPrompt?,
    onAction: (ShellAction) -> Unit,
    shared: Boolean = false,
) {
    val ready = prompt as? SignOutPrompt.Ready ?: return
    val work = ready.work
    val parts =
        if (shared) {
            listOf(stringResource(R.string.sso_shared_info), stringResource(R.string.sign_out_drafts_warning))
        } else {
            signOutText(work, LocalConfiguration.current.locales[0]).map { textOf(it) }
        }
    val unsent = work?.hasUploads == true
    ConfirmDialog(
        text =
            ConfirmText(
                title = stringResource(if (unsent) R.string.outbox_sign_out_title else R.string.sign_out_confirm_title),
                body = parts.joinToString(PARAGRAPH),
                confirm = stringResource(if (unsent) R.string.outbox_sign_out_confirm else R.string.app_sign_out),
                dismiss = stringResource(R.string.outbox_stay),
            ),
        onConfirm = { onAction(ShellAction.ConfirmSignOut) },
        onDismiss = { onAction(ShellAction.DismissSignOut) },
        modifier = Modifier.testTag("sign-out-dialog"),
    )
}

private val PendingWork.hasUploads: Boolean
    get() = preparing > 0 || uploading > 0 || queued > 0 || failed > 0 || blocked > 0

internal fun signOutText(
    work: PendingWork?,
    locale: Locale,
): List<TextValue> =
    buildList {
        val numbers = NumberFormat.getIntegerInstance(locale)

        fun count(value: Int) = if (locale.country == "IN") IndianNumber.group(value.toLong()) else numbers.format(value)
        add(TextValue.Resource(R.string.sign_out_confirm_body))
        if (work != null && work.unresolvedOperations > work.unresolvedWork) {
            add(TextValue.Resource(R.string.sign_out_unconfirmed_jobs, listOf(count(work.unresolvedOperations - work.unresolvedWork))))
        }
        if (work != null && work.unresolvedWork > 0) {
            add(TextValue.Resource(R.string.sign_out_unconfirmed_work, listOf(count(work.unresolvedWork))))
        }
        if (work != null && work.hasUploads) {
            val counts = listOf(work.preparing, work.queued, work.uploading, work.failed, work.blocked).map(::count)
            add(TextValue.Resource(R.string.sign_out_queue_summary, counts))
            add(TextValue.Resource(R.string.sign_out_resume_note))
        }
        if (work == null || work.drafts > 0) add(TextValue.Resource(R.string.sign_out_drafts_warning))
    }

private const val PARAGRAPH = "\n\n"

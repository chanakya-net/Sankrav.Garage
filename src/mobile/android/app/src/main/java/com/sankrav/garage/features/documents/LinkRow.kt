package com.sankrav.garage.features.documents

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import com.sankrav.garage.R
import com.sankrav.garage.core.documents.CodeEmailStatus
import com.sankrav.garage.core.documents.DocumentKind
import com.sankrav.garage.core.documents.DocumentLinkDto
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.LinkStatus
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.StatusLabel
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

/**
 * One customer link under its version. Status and code email are separate facts: a link can be active while its code
 * email failed. Resend and revoke appear only while the link is live.
 */
@Composable
internal fun LinkRow(
    model: DocumentsModel,
    link: DocumentLinkDto,
    zone: String,
    kind: DocumentKind = DocumentKind.Intake,
) {
    val now = Instant.now()
    val status = DocumentRules.status(link, now)
    val locale = LocalConfiguration.current.locales[0]
    val ends = WorkshopDates.formatStamp(link.endsAt.toString(), zone, locale)
    Surface(Modifier.fillMaxWidth(), shape = Scale.tile, color = MaterialTheme.colorScheme.surfaceContainerLow) {
        Column(
            Modifier.fillMaxWidth().padding(Scale.cardPad),
            verticalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            Column(
                Modifier.fillMaxWidth().semantics(mergeDescendants = true) {}.testTag("link-row"),
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
            ) {
                FlowRow(
                    Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalArrangement = Arrangement.spacedBy(Scale.xs),
                    itemVerticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(link.recipientEmailMasked, style = MaterialTheme.typography.titleSmall)
                    StatusLabel(statusLabel(status), statusTone(status))
                }
                Text(stringResource(R.string.documents_ends_on, ends), style = MaterialTheme.typography.bodySmall)
                Text(codeLabel(link), style = MaterialTheme.typography.bodySmall, color = codeColor(link.codeEmailStatus))
                LockDetail(link, status, zone, kind)
            }
            if (model.desk && DocumentRules.live(link, now)) {
                val idle = !LocalBusy.current && model.state.retryAt == null
                FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    TextButton(onClick = { model.links.resend(link) }, enabled = idle, modifier = Modifier.testTag("link-resend")) {
                        Text(stringResource(R.string.documents_resend_code_button))
                    }
                    TextButton(
                        onClick = { model.links.askRevoke(link) },
                        enabled = idle,
                        modifier = Modifier.testTag("link-revoke"),
                    ) {
                        Text(stringResource(R.string.documents_revoke_button), color = MaterialTheme.colorScheme.error)
                    }
                }
            }
        }
    }
}

/** A timed lock lifts by itself; the daily or short-code limit lasts until a new code is sent. */
@Composable
private fun LockDetail(
    link: DocumentLinkDto,
    status: LinkStatus,
    zone: String,
    kind: DocumentKind,
) {
    if (status != LinkStatus.Locked) return
    val text =
        if (DocumentRules.lockedUntilResend(link)) {
            val res =
                if (kind == DocumentKind.Intake) {
                    R.string.documents_lock_reason_short_code_limit
                } else {
                    R.string.documents_locked_until_resend
                }
            stringResource(res)
        } else {
            val until = link.lockedUntil ?: return
            val locale = LocalConfiguration.current.locales[0]
            stringResource(R.string.documents_locked_until, WorkshopDates.formatStamp(until.toString(), zone, locale))
        }
    Text(text, style = MaterialTheme.typography.bodySmall, color = toneColors(Tone.Warning).content)
}

@Composable
private fun statusLabel(status: LinkStatus) =
    stringResource(
        when (status) {
            LinkStatus.Active -> R.string.documents_link_status_active
            LinkStatus.Locked -> R.string.documents_link_status_locked
            LinkStatus.Expired -> R.string.documents_link_status_expired
            LinkStatus.DeletedAfterDelivery -> R.string.documents_link_status_deleted_after_delivery
            LinkStatus.Revoked -> R.string.documents_link_status_revoked
        },
    )

private fun statusTone(status: LinkStatus) =
    when (status) {
        LinkStatus.Active -> Tone.Success
        LinkStatus.Locked -> Tone.Warning
        else -> Tone.Neutral
    }

@Composable
private fun codeLabel(link: DocumentLinkDto): String {
    val whatsApp = DocumentRules.isSentByWhatsApp(link.recipientEmailMasked)
    val res =
        when (link.codeEmailStatus) {
            CodeEmailStatus.Sent -> {
                if (whatsApp) R.string.documents_whatsapp_status_sent else R.string.documents_email_status_sent
            }

            CodeEmailStatus.Failed -> {
                if (whatsApp) R.string.documents_whatsapp_status_failed else R.string.documents_email_status_failed
            }

            CodeEmailStatus.Queued, CodeEmailStatus.Unknown -> {
                if (whatsApp) R.string.documents_whatsapp_status_queued else R.string.documents_email_status_queued
            }
        }
    return stringResource(res)
}

@Composable
private fun codeColor(status: CodeEmailStatus) =
    if (status == CodeEmailStatus.Failed) toneColors(Tone.Danger).content else MaterialTheme.colorScheme.onSurfaceVariant

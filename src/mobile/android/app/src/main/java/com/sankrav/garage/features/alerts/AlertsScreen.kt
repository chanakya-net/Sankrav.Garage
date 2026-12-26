package com.sankrav.garage.features.alerts

import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.alerts.StaffAlertDto
import com.sankrav.garage.core.alerts.StaffAlertKind
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/**
 * Screen 15: newest first. Unread alert cards carry a primary border and dot; tapping opens the job's Work tab.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AlertsScreen(
    model: AlertsModel,
    polling: Boolean,
    onOpen: (StaffAlertDto) -> Unit,
) {
    val state = model.state
    val alerts = state.alerts
    val cooling = secondsUntil(state.retryAt) > 0
    Column(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).testTag("alerts")) {
        AlertsHeader(model, cooling)
        val inset = Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs)
        if (cooling) Box(inset) { retryCountdown(state.retryAt) }
        if (polling) NoticeBanner(stringResource(R.string.alerts_polling_notice), Tone.Info, inset)
        if (state.held) NoticeBanner(stringResource(R.string.alerts_unsaved_changes), Tone.Warning, inset)
        if (alerts != null) state.error?.let { NoticeBanner(stringResource(it), Tone.Danger, inset) }
        when {
            alerts == null && state.failed -> {
                CompositionLocalProvider(LocalBusy provides cooling) {
                    ErrorState(stringResource(state.error ?: R.string.error_generic), stringResource(R.string.app_retry), model::refresh)
                }
            }

            alerts == null -> {
                ListSkeleton(stringResource(R.string.app_loading))
            }

            else -> {
                val refresh = { if (!cooling) model.refresh() }
                PullToRefreshBox(isRefreshing = state.loading, onRefresh = refresh, modifier = Modifier.weight(1f).fillMaxWidth()) {
                    if (alerts.alerts.isEmpty()) {
                        EmptyState(stringResource(R.string.alerts_empty), Modifier.fillMaxSize())
                    } else {
                        LazyColumn(
                            Modifier.fillMaxSize(),
                            contentPadding = PaddingValues(Scale.gap),
                            verticalArrangement = Arrangement.spacedBy(Scale.field),
                        ) {
                            items(alerts.alerts, key = { it.id }) { alert -> AlertRow(alert) { onOpen(alert) } }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun AlertsHeader(
    model: AlertsModel,
    cooling: Boolean,
) {
    val state = model.state
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), color = scheme.surfaceContainerLowest) {
        Column(Modifier.fillMaxWidth()) {
            Row(
                Modifier.fillMaxWidth().heightIn(min = Scale.control).padding(start = Scale.gap, end = Scale.xs),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(stringResource(R.string.alerts_heading), Modifier.weight(1f), style = MaterialTheme.typography.headlineSmall)
                if (state.unread > 0) {
                    TextButton(
                        onClick = model::markAllRead,
                        enabled = !state.marking && !cooling,
                        modifier = Modifier.testTag("alerts-read-all"),
                    ) { Text(stringResource(R.string.alerts_mark_all_read)) }
                }
            }
            HorizontalDivider(thickness = Scale.divider, color = scheme.outlineVariant)
        }
    }
}

@Composable
private fun AlertRow(
    alert: StaffAlertDto,
    onOpen: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val locale = LocalConfiguration.current.locales[0]
    val status = stringResource(if (alert.unread) R.string.alerts_unread else R.string.alerts_read)
    Surface(
        onClick = onOpen,
        modifier =
            Modifier
                .fillMaxWidth()
                .semantics(mergeDescendants = true) { stateDescription = status }
                .testTag("alert-row"),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, if (alert.unread) scheme.primary else scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.cardPad), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            Row(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                FlowRow(
                    Modifier.weight(1f),
                    horizontalArrangement = Arrangement.spacedBy(Scale.sm),
                    verticalArrangement = Arrangement.spacedBy(Scale.xs),
                    itemVerticalAlignment = Alignment.CenterVertically,
                ) {
                    PlateBadge(alert.registration)
                    Text(
                        stringResource(R.string.jobs_job_number, alert.jobNumber),
                        style = NumberType.small,
                        color = scheme.onSurfaceVariant,
                    )
                }
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                    Text(
                        WorkshopDates.formatShort(alert.createdAt.toString(), null, locale),
                        style = NumberType.small,
                        color = scheme.onSurfaceVariant,
                    )
                    if (alert.unread) Box(Modifier.size(Scale.dot).background(scheme.primary, Scale.pill))
                }
            }
            Text(
                alertText(alert),
                style = if (alert.unread) MaterialTheme.typography.titleSmall else MaterialTheme.typography.bodyLarge,
                color = scheme.onSurface,
            )
            alert.customerComment?.takeIf { it.isNotBlank() }?.let { comment ->
                Surface(Modifier.fillMaxWidth(), shape = Scale.corner, color = scheme.surfaceContainerLow) {
                    Text(
                        stringResource(R.string.alerts_customer_comment, comment),
                        modifier = Modifier.padding(Scale.field),
                        style = MaterialTheme.typography.bodyMedium,
                        color = scheme.onSurfaceVariant,
                        maxLines = 3,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
    }
}

/** The alert's sentence. An alert without an estimate version uses wording that does not mention one. */
@Composable
internal fun alertText(alert: StaffAlertDto): String {
    val version = alert.estimateVersion?.toString()
    return when (alert.kind) {
        StaffAlertKind.ApprovalAnswered -> {
            val approved = (alert.approvedCount ?: 0).toString()
            val declined = (alert.declinedCount ?: 0).toString()
            if (version == null) {
                stringResource(R.string.alerts_kind_approval_answered_unversioned, approved, declined)
            } else {
                stringResource(R.string.alerts_kind_approval_answered, version, approved, declined)
            }
        }

        StaffAlertKind.ApprovalSentByMechanic -> {
            versioned(version, R.string.alerts_kind_approval_sent_by_mechanic, R.string.alerts_kind_approval_sent_by_mechanic_unversioned)
        }

        StaffAlertKind.ApprovalRequestExpired -> {
            versioned(version, R.string.alerts_kind_approval_request_expired, R.string.alerts_kind_approval_request_expired_unversioned)
        }

        StaffAlertKind.ApprovalRequestLocked -> {
            stringResource(R.string.alerts_kind_approval_request_locked)
        }

        StaffAlertKind.AnswerFlagged -> {
            versioned(version, R.string.alerts_kind_answer_flagged, R.string.alerts_kind_answer_flagged_unversioned)
        }

        StaffAlertKind.ApprovalEmailFailed -> {
            stringResource(R.string.alerts_kind_approval_email_failed)
        }

        StaffAlertKind.Unknown -> {
            stringResource(R.string.alerts_kind_unknown)
        }
    }
}

@Composable
private fun versioned(
    version: String?,
    @StringRes withVersion: Int,
    @StringRes without: Int,
): String = if (version == null) stringResource(without) else stringResource(withVersion, version)

package com.sankrav.garage

import android.Manifest
import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Icon
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import com.sankrav.garage.core.alerts.StaffAlertDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.work.ForgetDraft
import com.sankrav.garage.core.work.WorkDraft
import com.sankrav.garage.features.alerts.AlertsScreen
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsState
import com.sankrav.garage.features.staff.StaffScreen
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/** Opens [jobId] on its Work tab from any destination. The job screen itself verifies access. */
internal fun FeatureModels.openWork(
    jobId: String,
    onAction: (ShellAction) -> Unit,
) {
    onAction(ShellAction.Navigate(Destination.Jobs))
    jobs.openJob(jobId)
    jobs.selectTab(JobTab.Work)
}

/**
 * True when opening [jobId] would replace another open job that still has unsaved changes: an intake edit or a change
 * being sent, an open Work editor, or typed note text. Those belong to the open job and would be discarded.
 */
internal fun unsavedElsewhere(
    jobs: JobsState,
    work: WorkDraft?,
    note: String,
    jobId: String,
): Boolean {
    val detail = jobs.detail ?: return false
    if (detail.jobId == jobId) return false
    return detail.edit != null || detail.sending || (work != null && work !is ForgetDraft) || note.isNotBlank()
}

/**
 * Opens an alert from the list or a validated notification tap: its job's Work, marking it read. When that would discard
 * unsaved changes on another open job, the alert stays unread on Alerts with a notice instead. Null shows Alerts.
 */
internal fun FeatureModels.openAlert(
    alert: StaffAlertDto?,
    onAction: (ShellAction) -> Unit,
) {
    if (alert == null) return onAction(ShellAction.Navigate(Destination.Alerts))
    if (unsavedElsewhere(jobs.state.value, tabs.work.state.draft, tabs.notes.draft.text, alert.jobId)) {
        onAction(ShellAction.Navigate(Destination.Alerts))
        shell.alerts.hold()
        return
    }
    shell.alerts.open(alert) { openWork(it, onAction) }
}

/**
 * Alerts follow the foreground: a read on every start, polling only while started and only when push is not usable,
 * a refresh for each validated or dropped push, and a notification tap routed once its workspace is active. Each start
 * also rechecks notification access, which can change in system settings while the app is away.
 */
@Composable
internal fun ObserveAlerts(
    workspace: Workspace,
    features: FeatureModels,
    onAction: (ShellAction) -> Unit,
) {
    val shell = features.shell
    LifecycleStartEffect(workspace.epoch) {
        shell.push.foreground()
        shell.alerts.foreground(workspace)
        onStopOrDispose { shell.alerts.background() }
    }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(workspace.epoch, lifecycle) {
        // Hints only while started: in the background nothing reads alerts, and the next start reads them anyway.
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) { shell.push.hints.collect { shell.alerts.refresh() } }
    }
    val tap = shell.taps.pending
    LaunchedEffect(tap, workspace.epoch) {
        if (tap == null) return@LaunchedEffect
        shell.taps.take()
        // A tap for another person, workshop or an ended workspace is dropped; it never switches anything.
        if (!shell.push.matches(tap.bindingId, workspace)) return@LaunchedEffect
        // Nothing moves until the server list confirms the alert; the tap itself authorizes nothing.
        shell.alerts.openFromPush(workspace, tap.alertId) { features.openAlert(it, onAction) }
    }
}

@Composable
internal fun AlertsDestination(
    features: FeatureModels,
    onAction: (ShellAction) -> Unit,
) {
    val shell = features.shell
    val ready by shell.push.ready.collectAsStateWithLifecycle()
    val allowed by shell.push.allowed.collectAsStateWithLifecycle()
    LaunchedEffect(shell.alerts) { shell.alerts.opened() }
    val asking = shell.push.configured && !allowed
    Column(Modifier.fillMaxSize()) {
        if (asking) NotificationsBanner(onResult = shell.push::foreground)
        AlertsScreen(shell.alerts, polling = !ready && !asking) { features.openAlert(it, onAction) }
    }
}

/**
 * Asks for notification permission only from an explicit tap, with the reason in plain words first. When Android
 * shows no dialog (refused for good, or notifications turned off for the app), the app's notification settings open.
 */
@Composable
private fun NotificationsBanner(onResult: () -> Unit) {
    val activity = LocalActivity.current
    // Saved across recreation: rotating while the dialog is open must not turn an explicit refusal into a settings jump.
    var rationale by rememberSaveable { mutableStateOf(false) }
    val launcher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (activity != null && !NotificationManagerCompat.from(activity).areNotificationsEnabled()) {
                val asked = rationale || activity.shouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS)
                if (granted || !asked) openNotificationSettings(activity)
            }
            onResult()
        }
    NoticeBanner(
        stringResource(R.string.alerts_notifications_rationale),
        Tone.Info,
        Modifier.padding(horizontal = Scale.gap, vertical = Scale.sm),
        actionLabel = stringResource(R.string.alerts_notifications_allow),
        onAction = {
            rationale = activity?.shouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS) == true
            launcher.launch(Manifest.permission.POST_NOTIFICATIONS)
        },
    )
}

private fun openNotificationSettings(activity: Activity) {
    val settings = Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, activity.packageName)
    try {
        activity.startActivity(settings)
    } catch (_: ActivityNotFoundException) {
        // No settings screen on this device: the banner stays and alerts keep polling.
    }
}

@Composable
internal fun StaffDestination(
    workspace: Workspace,
    features: FeatureModels,
    snackbar: SnackbarHostState,
) = StaffScreen(features.shell.staff, workspace, snackbar)

/** The destination icon, with the unread count on Alerts. */
@Composable
internal fun DestinationIcon(
    destination: Destination,
    unread: Int,
) {
    if (destination != Destination.Alerts || unread == 0) return Icon(painterResource(destination.icon), null)
    val label = stringResource(R.string.alerts_title, unread.toString())
    BadgedBox(
        badge = { Badge { Text(if (unread > MAX_BADGE) "$MAX_BADGE+" else unread.toString()) } },
        modifier = Modifier.semantics { contentDescription = label },
    ) { Icon(painterResource(destination.icon), null) }
}

private const val MAX_BADGE = 99

package com.sankrav.garage.features.jobs

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.StatusLabel
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

/** Everything Job Detail can ask for. [back] is null in two-pane mode, where the list stays beside the job. */
internal interface DetailActions {
    val back: (() -> Unit)?
    val intake: IntakeActions

    val customerLoading: Boolean

    fun editCustomer()

    fun retry()

    fun move(target: JobWorkStatus)

    fun openSheet(sheet: Sheet)

    fun selectTab(tab: JobTab)

    fun retryHistory()
}

/** Status moves offered for [job]: strictly its allowed statuses, never Delivered, which is a dedicated command. */
internal fun statusMoves(
    job: JobDetailDto,
    canReopen: Boolean,
): List<JobWorkStatus> =
    job.allowedStatuses
        .filter {
            !job.workStatus.closed && it != job.workStatus && it != JobWorkStatus.Delivered && it != JobWorkStatus.Unknown &&
                (job.workStatus != JobWorkStatus.WorkComplete || (canReopen && it == JobWorkStatus.InProgress))
        }.distinct()

/** Screen 10: the open job, its actions and its tabs. Shows honest loading and failure states before the job arrives. */
@Composable
internal fun JobDetailPane(
    state: JobsState,
    detail: DetailState,
    tabs: TabHost,
    actions: DetailActions,
    modifier: Modifier = Modifier,
) {
    val job = detail.job
    when {
        job != null -> {
            var expanded by rememberSaveable(job.id) { mutableStateOf(false) }
            Column(modifier.testTag("job-detail")) {
                JobOverview(state, detail, job, actions) { expanded = true }
                detail.problem?.let { NoticeBanner(stringResource(it.message), Tone.Danger) }
                Box(Modifier.weight(1f).fillMaxWidth().testTag("job-scroll")) {
                    JobTabs(state, detail, job, tabs, actions)
                }
                ProgressAction(state, detail, job, actions)
            }
            if (expanded) {
                GarageSheet(onDismiss = { expanded = false }, title = stringResource(R.string.ui_details)) {
                    PlateBadge(job.registrationNumber)
                    StatusLabel(status(job.workStatus).resolve(), statusTone(job.workStatus))
                    ContactRow(job, actions, state.mayEditCustomer)
                    DetailHeader(state, detail, job, actions)
                }
            }
        }

        detail.problem != null -> {
            Column(modifier) {
                actions.back?.let { BackRow(it) }
                ErrorState(
                    title = stringResource(detail.problem.message),
                    retryLabel = stringResource(R.string.app_retry),
                    onRetry = actions::retry,
                )
            }
        }

        else -> {
            Column(modifier) {
                actions.back?.let { BackRow(it) }
                DetailSkeleton()
            }
        }
    }
}

@Composable
private fun BackRow(back: () -> Unit) {
    IconButton(onClick = back, modifier = Modifier.padding(start = Scale.xs).testTag("job-back")) {
        Icon(painterResource(R.drawable.ic_arrow_back), contentDescription = stringResource(R.string.back))
    }
}

@Composable
private fun DetailSkeleton() {
    val block = MaterialTheme.colorScheme.surfaceContainerHigh
    Column(
        Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        val label = stringResource(R.string.app_loading)
        Box(Modifier.size(Scale.skeletonPlateWidth, Scale.skeletonPlateHeight).background(block, Scale.plate))
        Box(Modifier.fillMaxWidth(HALF).height(Scale.skeletonTitle).background(block, Scale.skeleton))
        Box(Modifier.fillMaxWidth(THREE_QUARTERS).height(Scale.skeletonLine).background(block, Scale.skeleton))
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun DetailHeader(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
) {
    Column(
        Modifier.fillMaxWidth().padding(start = Scale.gap, end = Scale.gap, top = Scale.sm, bottom = Scale.sm),
        verticalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        Summary(job, showAssignee = !state.desk || job.workStatus.workLocked)
        if (job.workStatus == JobWorkStatus.WorkComplete) {
            Text(stringResource(R.string.job_completed_locked), style = MaterialTheme.typography.bodyMedium)
        }
        detail.problem?.let { NoticeBanner(stringResource(it.message), Tone.Danger) }
        if (!job.workStatus.closed) Actions(state, detail, job, actions)
    }
}

private fun primaryMove(
    job: JobDetailDto,
    detail: DetailState,
    canReopen: Boolean,
): JobWorkStatus? {
    if (detail.edit != null || job.workStatus.workLocked) return null
    if (detail.tab != JobTab.Intake && detail.tab != JobTab.Work) return null
    return statusMoves(job, canReopen).firstOrNull { it != JobWorkStatus.Cancelled }
}

@Composable
private fun ProgressAction(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
) {
    val target = primaryMove(job, detail, state.canReopen) ?: return
    val wait = secondsUntil(state.jobRetryAt)
    val label =
        if (job.workStatus == JobWorkStatus.Open && target == JobWorkStatus.InProgress) {
            stringResource(R.string.ui_start)
        } else {
            stringResource(R.string.jobs_detail_move_to, stringResource(statusLabel(target)))
        }
    Surface(Modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.surfaceContainerLowest) {
        Column(Modifier.fillMaxWidth()) {
            HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            Box(Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.field), contentAlignment = Alignment.CenterEnd) {
                PrimaryButton(
                    label,
                    { actions.move(target) },
                    Modifier.widthIn(max = Scale.form).fillMaxWidth().testTag("move-" + target.name),
                    enabled = !detail.sending && !LocalBusy.current && wait == 0L,
                    inProgress = detail.sending,
                )
            }
        }
    }
}

@Composable
private fun ContactRow(
    job: JobDetailDto,
    actions: DetailActions,
    canEditCustomer: Boolean,
) {
    FlowRow(
        horizontalArrangement = Arrangement.spacedBy(Scale.gap),
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Column {
            val customer = labelled(stringResource(R.string.jobs_detail_customer_at_intake), job.customerName)
            Text(
                job.customerName,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.semantics { contentDescription = customer },
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.onSurface,
            )
            job.makeModel?.takeIf { it.isNotBlank() }?.let {
                val vehicle = labelled(stringResource(R.string.jobs_detail_vehicle), it)
                Text(
                    it,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.semantics { contentDescription = vehicle },
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (canEditCustomer) {
                IconButton(
                    onClick = actions::editCustomer,
                    enabled = !actions.customerLoading && !LocalBusy.current,
                    modifier = Modifier.size(Scale.target).testTag("job-edit-customer"),
                ) {
                    Icon(
                        painterResource(R.drawable.ic_edit_customer),
                        stringResource(R.string.intake_edit_customer),
                        tint = MaterialTheme.colorScheme.primary,
                    )
                }
            }
            DialButton(job.customerPhone)
        }
    }
}

/** Opens the phone's dialer with the number filled in. Needs no call permission. */
@Composable
private fun DialButton(phone: String) {
    val number = PhoneFormat.dialNumber(phone) ?: return
    val context = LocalContext.current
    val label = stringResource(R.string.jobs_call_customer)
    OutlinedButton(
        onClick = {
            try {
                context.startActivity(Intent(Intent.ACTION_DIAL, Uri.fromParts(TEL, number, null)))
            } catch (_: ActivityNotFoundException) {
                // A phone without a dialer (some tablets): the number stays on screen to read out.
            }
        },
        modifier = Modifier.heightIn(min = Scale.target).testTag("dial"),
        shape = Scale.pill,
    ) {
        Icon(painterResource(R.drawable.ic_call), contentDescription = label, modifier = Modifier.size(Scale.icon))
        Text(PhoneFormat.group(phone), modifier = Modifier.padding(start = Scale.sm), style = NumberType.body)
    }
}

@Composable
private fun Summary(
    job: JobDetailDto,
    showAssignee: Boolean,
) {
    val locale = currentLocale()
    val status = JobStatus.fromRaw(job.workStatus.name)
    val now = Instant.now()
    val overdue =
        status != null && WorkshopDates.isHandoverOverdue(job.expectedHandover?.toString(), status, job.timeZone, now)
    val handover = job.expectedHandover?.let { dueText(it, overdue, locale) } ?: TextValue.Resource(R.string.jobs_detail_not_recorded)
    FlowRow(
        horizontalArrangement = Arrangement.spacedBy(Scale.section),
        verticalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        val danger = toneColors(Tone.Danger).content
        SummaryItem(stringResource(R.string.jobs_fields_expected_handover), handover.resolve(), danger.takeIf { overdue })
        val opened = WorkshopDates.formatShort(job.openedAt.toString(), job.timeZone, locale)
        SummaryItem(stringResource(R.string.jobs_detail_opened), opened, null)
        if (showAssignee) {
            SummaryItem(stringResource(R.string.jobs_detail_assignee), assigneeText(job), null)
        }
    }
}

@Composable
private fun assigneeText(job: JobDetailDto): String = job.assignee?.displayName ?: stringResource(R.string.jobs_unassigned)

@Composable
private fun SummaryItem(
    label: String,
    value: String,
    color: Color?,
) {
    Column {
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodyLarge, color = color ?: MaterialTheme.colorScheme.onSurface)
    }
}

@Composable
private fun Actions(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
) {
    val moves = statusMoves(job, state.canReopen)
    val primary = primaryMove(job, detail, state.canReopen)
    val forward = moves.filter { it != JobWorkStatus.Cancelled && it != primary }
    // Inside the server's Retry-After every change waits, with the seconds left shown above the actions.
    val wait = secondsUntil(state.jobRetryAt)
    val enabled = !detail.sending && !LocalBusy.current && wait == 0L
    val section = stringResource(R.string.jobs_detail_actions)
    Column(Modifier.semantics { paneTitle = section }) {
        if (wait > 0L) {
            NoticeBanner(
                stringResource(R.string.error_retry_after_seconds, localizedCount(wait)),
                Tone.Warning,
                Modifier.padding(top = Scale.xs).testTag("job-cooldown"),
            )
        }
        if (moves.isNotEmpty()) {
            // The moves sit a full gap below the summary and clear of the divider, so the filled button reads on its own.
            FlowRow(
                modifier = Modifier.padding(top = Scale.xs, bottom = Scale.field),
                horizontalArrangement = Arrangement.spacedBy(Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.sm),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                forward.forEachIndexed { index, target ->
                    MoveButton(target, primary = index == 0 && detail.edit == null, sending = detail.sending, enabled = enabled) {
                        actions.move(target)
                    }
                }
                if (JobWorkStatus.Cancelled in moves) {
                    TextButton(
                        onClick = { actions.move(JobWorkStatus.Cancelled) },
                        enabled = enabled,
                        modifier = Modifier.heightIn(min = Scale.target).testTag("cancel-job"),
                        colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                    ) { Text(stringResource(R.string.jobs_detail_confirm_cancel)) }
                }
            }
        }
        if (job.workStatus.workLocked) return@Column
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        SelectorRow(stringResource(R.string.jobs_detail_delay_reason), delay(job.delayReason).resolve(), enabled, "delay") {
            actions.openSheet(Sheet.Delay)
        }
        if (state.desk) {
            HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
            SelectorRow(stringResource(R.string.jobs_detail_assign), assigneeText(job), enabled, "assign") {
                actions.openSheet(Sheet.Assign)
            }
        }
    }
}

@Composable
private fun MoveButton(
    target: JobWorkStatus,
    primary: Boolean,
    sending: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    val label = stringResource(R.string.jobs_detail_move_to, stringResource(statusLabel(target)))
    val modifier = Modifier.testTag("move-" + target.name)
    if (primary) {
        PrimaryButton(label, onClick, modifier, enabled = enabled, inProgress = sending)
    } else {
        FilledTonalButton(onClick, modifier.heightIn(min = Scale.control), enabled = enabled, shape = Scale.corner) { Text(label) }
    }
}

/** A setting-style row: what it is, its value now, and a chevron. The whole row is the target. */
@Composable
private fun SelectorRow(
    label: String,
    value: String,
    enabled: Boolean,
    tag: String,
    onClick: () -> Unit,
) {
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .heightIn(min = Scale.control)
                .clickable(enabled = enabled, role = Role.Button, onClick = onClick)
                .padding(vertical = Scale.sm)
                .testTag(tag),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(value, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
        }
        Icon(painterResource(R.drawable.ic_chevron_right), contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
        Box(Modifier.width(Scale.xs))
    }
}

private const val TEL = "tel"
private const val HALF = 0.5f
private const val THREE_QUARTERS = 0.75f

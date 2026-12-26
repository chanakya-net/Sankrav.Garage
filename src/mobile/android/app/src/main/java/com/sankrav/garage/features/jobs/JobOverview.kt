package com.sankrav.garage.features.jobs

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PlateSize
import com.sankrav.garage.core.ui.StatusLabel
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

internal val LocalJobSplit = staticCompositionLocalOf<MutableState<Boolean>?> { null }

/** Pinned job identity with HSRP plate, status pill, vehicle/customer context and one-tap floor action strip. */
@Composable
internal fun JobOverview(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
    expand: () -> Unit,
) {
    val editing = detail.edit != null
    val scheme = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth().testTag("job-identity"), color = scheme.surfaceContainerLowest) {
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            val short = editing || maxHeight < Scale.short || LocalDensity.current.fontScale > 1.4f
            Column(Modifier.fillMaxWidth()) {
                JobToolbar(job, state.mayEditCustomer, actions, expand)
                if (short && !editing && this@BoxWithConstraints.maxHeight >= Scale.short) {
                    Box(Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs)) { PlateBadge(job.registrationNumber) }
                }
                if (!short) {
                    Column(
                        Modifier.fillMaxWidth().padding(start = Scale.gap, end = Scale.gap, bottom = Scale.field),
                        verticalArrangement = Arrangement.spacedBy(Scale.sm),
                    ) {
                        Vehicle(job)
                        QuickActionStrip(state, detail, job, actions)
                    }
                }
            }
        }
    }
}

@Composable
private fun JobToolbar(
    job: JobDetailDto,
    canEditCustomer: Boolean,
    actions: DetailActions,
    expand: () -> Unit,
) {
    val split = LocalJobSplit.current
    val back = actions.back
    Row(
        Modifier.fillMaxWidth().padding(horizontal = Scale.xs, vertical = Scale.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (back != null) {
            IconButton(onClick = back, modifier = Modifier.testTag("job-back")) {
                Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back))
            }
        }
        Text(
            stringResource(R.string.jobs_job_number, jobNumberText(job.jobNumber)),
            modifier = Modifier.weight(1f).padding(start = if (back == null) Scale.field else Scale.xs),
            style = NumberType.title,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
        if (split != null) {
            TextButton(onClick = { split.value = !split.value }) {
                Text(stringResource(if (split.value) R.string.ui_full else R.string.ui_split))
            }
        }
        if (canEditCustomer) {
            IconButton(
                onClick = actions::editCustomer,
                enabled = !actions.customerLoading && !LocalBusy.current,
                modifier = Modifier.testTag("toolbar-edit-customer"),
            ) {
                Icon(
                    painterResource(R.drawable.ic_edit_customer),
                    stringResource(R.string.intake_edit_customer),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        IconButton(onClick = expand, modifier = Modifier.testTag("job-options")) {
            Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.ui_more))
        }
    }
}

@Composable
private fun Vehicle(job: JobDetailDto) {
    val scheme = MaterialTheme.colorScheme
    FlowRow(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        PlateBadge(job.registrationNumber, size = PlateSize.Large)
        StatusLabel(status(job.workStatus).resolve(), statusTone(job.workStatus))
    }
    Column(verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
        job.makeModel?.takeIf { it.isNotBlank() }?.let {
            Text(
                it,
                style = MaterialTheme.typography.titleMedium,
                color = scheme.onSurface,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Text(
            job.customerName,
            style = MaterialTheme.typography.bodyMedium,
            color = scheme.onSurfaceVariant,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
        DueLine(job)
    }
}

@Composable
private fun DueLine(job: JobDetailDto) {
    val date = job.expectedHandover
    val status = JobStatus.fromRaw(job.workStatus.name)
    val late = status != null && WorkshopDates.isHandoverOverdue(date?.toString(), status, job.timeZone, Instant.now())
    val due = date?.let { dueText(it, late, currentLocale()).resolve() } ?: stringResource(R.string.ui_undated)
    Text(
        text = due,
        style = MaterialTheme.typography.labelMedium,
        color = if (late) toneColors(Tone.Danger).content else MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun QuickActionStrip(
    state: JobsState,
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
) {
    val context = LocalContext.current
    val number = PhoneFormat.dialNumber(job.customerPhone)
    val locked = job.workStatus.workLocked
    val canMutate = !detail.sending && !LocalBusy.current && secondsUntil(state.jobRetryAt) == 0L
    Row(
        Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (number != null) {
            QuickPill(
                icon = R.drawable.ic_call,
                label = stringResource(R.string.jobs_call_customer),
                tone = null,
            ) {
                try {
                    context.startActivity(Intent(Intent.ACTION_DIAL, Uri.fromParts("tel", number, null)))
                } catch (_: ActivityNotFoundException) {
                    // No dialer on this device.
                }
            }
        }
        if (state.desk) {
            QuickPill(
                icon = R.drawable.ic_chat,
                label = stringResource(R.string.jobs_detail_tabs_documents),
                tone = Tone.Success,
            ) { actions.selectTab(JobTab.Documents) }
        }
        if (!locked) {
            val delayText = delay(job.delayReason).resolve()
            QuickPill(
                icon = R.drawable.ic_schedule,
                label = delayText,
                tone = if (job.delayReason.isDelay) Tone.Warning else null,
                enabled = canMutate,
                spoken = stringResource(R.string.ui_count, stringResource(R.string.jobs_detail_delay_reason), delayText),
            ) { actions.openSheet(Sheet.Delay) }
        }
        if (state.desk && !locked) {
            val assignee = job.assignee?.displayName ?: stringResource(R.string.jobs_unassigned)
            QuickPill(
                icon = R.drawable.ic_person,
                label = assignee,
                tone = null,
                enabled = canMutate,
                spoken = stringResource(R.string.ui_count, stringResource(R.string.jobs_detail_assign), assignee),
            ) { actions.openSheet(Sheet.Assign) }
        }
    }
}

@Composable
private fun QuickPill(
    icon: Int,
    label: String,
    tone: Tone?,
    enabled: Boolean = true,
    spoken: String? = null,
    onClick: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val colors = tone?.let { toneColors(it) }
    val bg = colors?.container ?: scheme.surfaceContainer
    val fg = colors?.content ?: scheme.onSurface
    val tint = colors?.accent ?: scheme.primary
    val border = if (colors == null) BorderStroke(Scale.stroke, scheme.outlineVariant) else null
    val description = if (spoken != null) Modifier.semantics { contentDescription = spoken } else Modifier
    Surface(
        onClick = onClick,
        enabled = enabled,
        shape = Scale.pill,
        color = bg,
        contentColor = fg,
        border = border,
        modifier = Modifier.heightIn(min = Scale.chipHeight).then(description),
    ) {
        Row(
            Modifier.padding(horizontal = Scale.field, vertical = Scale.xs),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            Icon(painterResource(icon), contentDescription = null, modifier = Modifier.size(Scale.iconSm), tint = tint)
            Text(label, style = MaterialTheme.typography.labelMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

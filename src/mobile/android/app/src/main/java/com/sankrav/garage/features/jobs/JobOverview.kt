package com.sankrav.garage.features.jobs

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.DpOffset
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

internal val LocalJobSplit = staticCompositionLocalOf<MutableState<Boolean>?> { null }

@Composable
internal fun JobOverview(
    detail: DetailState,
    job: JobDetailDto,
    actions: DetailActions,
    expand: () -> Unit,
) {
    Surface(Modifier.fillMaxWidth().testTag("job-identity"), color = MaterialTheme.colorScheme.surfaceContainerLowest) {
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            val showContext = detail.edit == null && maxHeight >= Scale.short
            Column {
                JobToolbar(job, actions, expand)
                if (showContext) Vehicle(job)
            }
        }
    }
}

@Composable
private fun JobToolbar(
    job: JobDetailDto,
    actions: DetailActions,
    expand: () -> Unit,
) {
    val split = LocalJobSplit.current
    val back = actions.back
    Row(
        Modifier.fillMaxWidth().padding(start = if (back == null) Scale.gap else Scale.xs, end = Scale.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (back != null) {
            IconButton(onClick = back, modifier = Modifier.testTag("job-back")) {
                Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back))
            }
        }
        Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically) {
            PlateBadge(job.registrationNumber, Modifier.weight(1f, fill = false))
            Text(
                stringResource(R.string.jobs_job_number, jobNumberText(job.jobNumber)),
                modifier = Modifier.padding(start = Scale.sm),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (split != null) {
            TextButton(onClick = { split.value = !split.value }) {
                Text(stringResource(if (split.value) R.string.ui_full else R.string.ui_split))
            }
        }
        PhoneFormat.dialNumber(job.customerPhone)?.let { number ->
            val context = LocalContext.current
            IconButton(onClick = {
                try {
                    context.startActivity(Intent(Intent.ACTION_DIAL, Uri.fromParts("tel", number, null)))
                } catch (_: ActivityNotFoundException) {
                    // The full number remains available in Details on tablets without a dialer.
                }
            }) {
                Icon(
                    painterResource(R.drawable.ic_call),
                    stringResource(R.string.jobs_call_customer),
                    tint = toneColors(Tone.Success).content,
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
    val emphasis = MaterialTheme.typography.labelLarge.fontWeight
    Row(
        Modifier.fillMaxWidth().padding(horizontal = Scale.gap),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            buildAnnotatedString {
                job.makeModel?.takeIf { it.isNotBlank() }?.let {
                    withStyle(SpanStyle(color = scheme.onSurface, fontWeight = emphasis)) { append(it) }
                    append(" · ")
                }
                append(job.customerName)
            },
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.bodySmall,
            color = scheme.onSurfaceVariant,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
        HandoverStatus(job)
    }
}

@Composable
private fun HandoverStatus(job: JobDetailDto) {
    var expanded by remember(job.id) { mutableStateOf(false) }
    val date = job.expectedHandover
    val stage = JobStatus.fromRaw(job.workStatus.name)
    val days = WorkshopDates.handoverDays(date, stage, job.timeZone, Instant.now())
    val late = days != null && days < 0
    val due = date?.let { dueText(it, late, currentLocale()).resolve() } ?: stringResource(R.string.ui_undated)
    val tone = days?.let(::handoverTone) ?: statusTone(job.workStatus)
    val colors = toneColors(tone)
    Box {
        Surface(
            onClick = { expanded = true },
            modifier = Modifier.testTag("job-status").semantics { stateDescription = due },
            color = colors.container,
            contentColor = colors.content,
            shape = Scale.pill,
        ) {
            Row(
                Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
                horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (days != null) {
                    val icon =
                        when {
                            late -> R.drawable.ic_overdue
                            days == 0L -> R.drawable.ic_schedule
                            else -> R.drawable.ic_check
                        }
                    Icon(painterResource(icon), null, Modifier.size(Scale.iconSm))
                }
                Text(
                    status(job.workStatus).resolve(),
                    modifier = Modifier.weight(1f, fill = false),
                    style = MaterialTheme.typography.labelMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Icon(
                    painterResource(R.drawable.ic_expand_more),
                    null,
                    Modifier.size(Scale.iconSm).rotate(if (expanded) 180f else 0f),
                )
            }
        }
        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            shape = Scale.corner,
            offset = DpOffset(Scale.xs, -Scale.xs),
            containerColor = MaterialTheme.colorScheme.surfaceContainerLowest,
            border = BorderStroke(Scale.stroke, MaterialTheme.colorScheme.outlineVariant),
        ) {
            HandoverDetails(job, late, due)
        }
    }
}

@Composable
private fun HandoverDetails(
    job: JobDetailDto,
    late: Boolean,
    due: String,
) {
    Column(
        Modifier.padding(horizontal = Scale.gap, vertical = Scale.xs),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
    ) {
        val date = job.expectedHandover
        if (late && date != null) {
            Text(
                stringResource(R.string.ui_overdue),
                style = MaterialTheme.typography.titleSmall,
                color = toneColors(Tone.Danger).content,
            )
            Text(
                stringResource(R.string.jobs_was_due, WorkshopDates.formatDate(date, currentLocale())),
                modifier = Modifier.testTag("job-due"),
                style = MaterialTheme.typography.bodyMedium,
            )
        } else {
            Text(due, modifier = Modifier.testTag("job-due"), style = MaterialTheme.typography.bodyMedium)
        }
        if (job.delayReason.isDelay && !job.workStatus.workLocked) {
            Row(
                Modifier.padding(top = Scale.xs),
                horizontalArrangement = Arrangement.spacedBy(Scale.xs),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                val warning = toneColors(Tone.Warning).content
                Icon(painterResource(R.drawable.ic_schedule), null, Modifier.size(Scale.iconSm), tint = warning)
                Text(delay(job.delayReason).resolve(), style = MaterialTheme.typography.labelMedium, color = warning)
            }
        }
    }
}

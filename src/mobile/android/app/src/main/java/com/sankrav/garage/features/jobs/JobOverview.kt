package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.time.Instant

internal val LocalJobSplit = staticCompositionLocalOf<MutableState<Boolean>?> { null }

@Composable
internal fun JobOverview(
    job: JobDetailDto,
    back: (() -> Unit)?,
    editing: Boolean,
    expand: () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxWidth().testTag("job-identity")) {
        val short = editing || maxHeight < Scale.short || LocalDensity.current.fontScale > 1.4f
        val wide = maxWidth >= Scale.mediumBreakpoint
        Column {
            JobToolbar(job, back, expand, short || wide)
            if (short && !editing && this@BoxWithConstraints.maxHeight >= Scale.short) {
                Text(
                    PlateFormat.group(job.registrationNumber),
                    Modifier.padding(horizontal = Scale.gap),
                    style = MaterialTheme.typography.titleSmall,
                )
            }
            if (!short) {
                if (wide) {
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .background(MaterialTheme.colorScheme.surfaceContainer)
                            .padding(Scale.section),
                        horizontalArrangement = Arrangement.spacedBy(Scale.gap),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(2f)) { Vehicle(job) }
                        Column(Modifier.weight(1f)) {
                            Quiet(stringResource(R.string.jobs_fields_expected_handover))
                            Due(job)
                        }
                        Column(Modifier.weight(1f)) {
                            Quiet(stringResource(R.string.jobs_detail_assignee))
                            Text(job.assignee?.displayName ?: stringResource(R.string.jobs_unassigned))
                        }
                    }
                } else {
                    Column(Modifier.padding(horizontal = Scale.gap)) {
                        Vehicle(job)
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            Box(Modifier.weight(1f)) { Due(job) }
                            DetailsButton(expand)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun JobToolbar(
    job: JobDetailDto,
    back: (() -> Unit)?,
    expand: () -> Unit,
    details: Boolean,
) {
    val split = LocalJobSplit.current
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        if (back != null) {
            IconButton(onClick = back, modifier = Modifier.testTag("job-back")) {
                Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back))
            }
        }
        Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.jobs_job_number, jobNumberText(job.jobNumber)), style = MaterialTheme.typography.titleMedium)
        }
        if (details) DetailsButton(expand)
        if (split != null) {
            TextButton(onClick = { split.value = !split.value }) {
                Text(stringResource(if (split.value) R.string.ui_full else R.string.ui_split))
            }
        }
    }
}

@Composable
private fun DetailsButton(expand: () -> Unit) {
    TextButton(onClick = expand, modifier = Modifier.testTag("job-options")) { Text(stringResource(R.string.ui_details)) }
}

@Composable
private fun Vehicle(job: JobDetailDto) {
    FlowRow(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Text(PlateFormat.group(job.registrationNumber), style = MaterialTheme.typography.titleMedium)
        Text(
            status(job.workStatus).resolve(),
            color = toneColors(statusTone(job.workStatus)).content,
            style = MaterialTheme.typography.labelLarge,
        )
    }
    Quiet(listOfNotNull(job.makeModel, job.customerName).joinToString(" · "))
}

@Composable
private fun Quiet(value: String) {
    Text(
        value,
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
    )
}

@Composable
private fun Due(job: JobDetailDto) {
    val date = job.expectedHandover
    val status = JobStatus.fromRaw(job.workStatus.name)
    val late = status != null && WorkshopDates.isHandoverOverdue(date?.toString(), status, job.timeZone, Instant.now())
    Text(
        date?.let { dueText(it, late, currentLocale()).resolve() } ?: stringResource(R.string.ui_undated),
        style = MaterialTheme.typography.bodyMedium,
        color = if (late) toneColors(Tone.Danger).content else MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

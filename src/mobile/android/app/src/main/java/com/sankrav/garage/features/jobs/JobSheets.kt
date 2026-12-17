package com.sankrav.garage.features.jobs

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobAssigneeDto
import com.sankrav.garage.core.api.JobDelayReason
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.ConflictRow
import com.sankrav.garage.core.ui.ConflictSheet
import com.sankrav.garage.core.ui.ConflictText
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.OptionSheet
import com.sankrav.garage.theme.Scale

/** Pickers, the cancel confirmation and the conflict comparison. They live in the model, so a fold keeps them open. */
@Composable
internal fun JobSheets(
    state: JobsState,
    model: JobsModel,
) {
    val job = state.detail?.job?.takeUnless { it.workStatus.workLocked }
    when (state.sheet) {
        Sheet.StatusFilter -> StatusFilterSheet(state.book.filter, model)
        Sheet.Delay -> job?.let { DelaySheet(it, model) }
        Sheet.Assign -> job?.let { AssignSheet(it, state.assignees, model) }
        Sheet.ConfirmCancel -> job?.let { CancelDialog(it, model) }
        null -> Unit
    }
    state.detail?.conflict?.let { ConflictPrompt(it, state.assignees, model) }
}

@Composable
private fun StatusFilterSheet(
    selected: StatusFilter,
    model: JobsModel,
) {
    val labels = StatusFilter.choices.associateWith { filterLabel(it) }
    OptionSheet(
        title = stringResource(R.string.jobs_status_filter_label),
        options = StatusFilter.choices,
        selected = selected,
        label = { labels.getValue(it) },
        onSelect = model::setFilter,
        onDismiss = model::closeSheet,
    )
}

@Composable
private fun DelaySheet(
    job: JobDetailDto,
    model: JobsModel,
) {
    val options = listOf(JobDelayReason.None, JobDelayReason.WaitingForApproval, JobDelayReason.WaitingForParts)
    val labels = options.associateWith { stringResource(delayLabel(it)) }
    OptionSheet(
        title = stringResource(R.string.jobs_detail_delay_reason),
        options = options,
        selected = job.delayReason,
        label = { labels.getValue(it) },
        onSelect = model::setDelay,
        onDismiss = model::closeSheet,
    )
}

@Composable
private fun AssignSheet(
    job: JobDetailDto,
    assignees: Load<List<JobAssigneeDto>>,
    model: JobsModel,
) {
    GarageSheet(onDismiss = model::closeSheet, title = stringResource(R.string.jobs_detail_assign)) {
        when (assignees) {
            is Load.Ready -> {
                val former = job.assignee?.takeIf { current -> assignees.value.none { it.memberId == current.memberId } }
                val people = assignees.value + listOfNotNull(former)
                Column(Modifier.selectableGroup().testTag("assignees")) {
                    OptionRow(stringResource(R.string.jobs_unassigned), job.assignee == null, { model.assign(null) })
                    people.forEach { person ->
                        OptionRow(
                            text = person.displayName,
                            selected = person.memberId == job.assignee?.memberId,
                            onClick = { model.assign(person.memberId) },
                            supporting = stringResource(roleLabel(person.role)),
                        )
                    }
                }
            }

            is Load.Failed -> {
                ErrorState(stringResource(assignees.problem.message), stringResource(R.string.app_retry), model::loadAssignees)
            }

            Load.Idle, Load.Loading -> {
                AssigneeSkeleton()
            }
        }
    }
}

@Composable
private fun AssigneeSkeleton() {
    val block = MaterialTheme.colorScheme.surfaceContainerHigh
    val label = stringResource(R.string.app_loading)
    Column(Modifier.fillMaxWidth().clearAndSetSemantics { contentDescription = label }) {
        repeat(SKELETON_ROWS) {
            Box(
                Modifier
                    .padding(vertical = Scale.field)
                    .fillMaxWidth(ROW_FRACTION)
                    .height(Scale.skeletonTitle)
                    .background(block, Scale.skeleton),
            )
        }
    }
}

@Composable
private fun CancelDialog(
    job: JobDetailDto,
    model: JobsModel,
) {
    ConfirmDialog(
        text =
            ConfirmText(
                title = stringResource(R.string.jobs_detail_confirm_cancel_title),
                body = stringResource(R.string.jobs_detail_confirm_cancel_message, jobNumberText(job.jobNumber)),
                confirm = stringResource(R.string.jobs_detail_confirm_cancel),
                dismiss = stringResource(R.string.jobs_detail_keep_job),
            ),
        onConfirm = model::confirmCancel,
        onDismiss = model::closeSheet,
    )
}

@Composable
private fun ConflictPrompt(
    conflict: Conflict,
    assignees: Load<List<JobAssigneeDto>>,
    model: JobsModel,
) {
    val known = (assignees as? Load.Ready)?.value.orEmpty() + listOfNotNull(conflict.original.assignee, conflict.current.assignee)
    val unassigned = stringResource(R.string.jobs_unassigned)
    val locale = currentLocale()
    val lines =
        conflictLines(conflict, locale) { memberId ->
            TextValue.Literal(memberId?.let { id -> known.firstOrNull { it.memberId == id }?.displayName } ?: unassigned)
        }
    val rows = lines.map { ConflictRow(stringResource(it.label), it.original.resolve(), it.mine.resolve(), it.theirs.resolve()) }
    ConflictSheet(
        rows = rows,
        text =
            ConflictText(
                title = stringResource(R.string.jobs_conflict_title),
                body = stringResource(R.string.jobs_conflict_body),
                original = stringResource(R.string.jobs_conflict_original),
                mine = stringResource(R.string.jobs_conflict_mine),
                theirs = stringResource(R.string.jobs_conflict_theirs),
                keepTheirs = stringResource(R.string.jobs_conflict_keep_theirs),
                applyMine = stringResource(R.string.jobs_conflict_apply_mine),
            ),
        onKeepTheirs = model::keepTheirs,
        onApplyMine = model::applyMine,
        onDismiss = model::dismissConflict,
    )
}

internal fun roleLabel(role: WorkshopRole): Int =
    when (role) {
        WorkshopRole.Owner -> R.string.roles_owner
        WorkshopRole.Manager -> R.string.roles_manager
        WorkshopRole.Adviser -> R.string.roles_adviser
        WorkshopRole.Mechanic, WorkshopRole.Unknown -> R.string.roles_mechanic
    }

private const val SKELETON_ROWS = 4
private const val ROW_FRACTION = 0.7f

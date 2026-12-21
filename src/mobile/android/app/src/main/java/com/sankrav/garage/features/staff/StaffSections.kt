package com.sankrav.garage.features.staff

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import com.sankrav.garage.R
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.staff.WorkshopMemberDto
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import java.time.Instant

internal fun WorkshopRole.labelRes(): Int =
    when (this) {
        WorkshopRole.Owner -> R.string.roles_owner
        WorkshopRole.Manager -> R.string.roles_manager
        WorkshopRole.Adviser -> R.string.roles_adviser
        WorkshopRole.Mechanic, WorkshopRole.Unknown -> R.string.roles_mechanic
    }

@Composable
internal fun TeamSection(model: StaffModel) {
    val state = model.state
    val forms = state.forms
    SectionHeader(stringResource(R.string.staff_invite_title))
    GarageTextField(
        value = forms.inviteEmail,
        onValueChange = { model.edit(forms.copy(inviteEmail = it)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.staff_invite_email),
                error = if (forms.inviteEmail.isNotBlank() && !forms.inviteValid) stringResource(R.string.error_invalid_email) else null,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Email, imeAction = ImeAction.Done),
            ),
        modifier = Modifier.testTag("staff-invite-email"),
    )
    Text(stringResource(R.string.staff_invite_role), style = MaterialTheme.typography.labelLarge)
    RolePicker(forms.inviteRole) { model.edit(forms.copy(inviteRole = it)) }
    PrimaryButton(
        text = stringResource(R.string.staff_invite_button),
        onClick = model::invite,
        modifier = Modifier.fillMaxWidth().testTag("staff-invite"),
        enabled = forms.inviteValid && state.retryAt == null,
        inProgress = state.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
    if (state.inviteUnconfirmed) NoticeBanner(stringResource(R.string.staff_invite_unconfirmed), Tone.Warning)
    Invitations(model)
    SectionHeader(stringResource(R.string.staff_members_heading))
    if (state.active.isEmpty()) Text(stringResource(R.string.staff_empty_members), color = MaterialTheme.colorScheme.onSurfaceVariant)
    state.active.forEach { MemberRow(model, it) }
    if (state.removed.isNotEmpty()) {
        SectionHeader(stringResource(R.string.staff_status_removed))
        state.removed.forEach { member ->
            Text(member.displayName, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/** One radio row per role: the labels stay whole in every language and at the largest text size. */
@Composable
private fun RolePicker(
    selected: WorkshopRole,
    onSelect: (WorkshopRole) -> Unit,
) {
    Column(Modifier.fillMaxWidth().selectableGroup().testTag("staff-invite-roles")) {
        StaffForms.ROLES.forEach { role ->
            OptionRow(stringResource(role.labelRes()), role == selected, { onSelect(role) })
        }
    }
}

@Composable
private fun Invitations(model: StaffModel) {
    val pending = model.state.pendingInvitations(Instant.now())
    if (pending.isEmpty()) return
    val locale = LocalConfiguration.current.locales[0]
    SectionHeader(stringResource(R.string.staff_pending_invitations))
    pending.forEach { invitation ->
        Column(Modifier.fillMaxWidth().semantics(mergeDescendants = true) {}.testTag("staff-invitation")) {
            Text(invitation.maskedEmail.orEmpty(), style = MaterialTheme.typography.bodyLarge)
            val status =
                when (invitation.deliveryState.lowercase()) {
                    "submitted" -> R.string.staff_delivery_submitted
                    "failed" -> R.string.staff_delivery_failed
                    "cancelled" -> R.string.staff_delivery_cancelled
                    "queued" -> R.string.staff_delivery_queued
                    else -> R.string.sso_unavailable
                }
            Text(stringResource(status), style = MaterialTheme.typography.bodyMedium)
            TextButton(onClick = { model.withdraw(invitation) }, enabled = !model.state.busy && model.state.retryAt == null) {
                Text(stringResource(R.string.staff_cancel))
            }
            val ends = WorkshopDates.formatShort(invitation.expiresAt.toString(), model.state.profile?.timeZone, locale)
            Text(
                stringResource(invitation.role.labelRes()) + " · " + stringResource(R.string.staff_invitation_expires, ends),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
    }
}

/** Name and contact, then the role as an inline menu. Self and the last Owner are explained instead of offered. */
@Composable
private fun MemberRow(
    model: StaffModel,
    member: WorkshopMemberDto,
) {
    val state = model.state
    val self = member.staffUserId == model.self
    val locked = self || state.lastOwner(member)
    Column(Modifier.fillMaxWidth().testTag("staff-member"), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(
                    if (self) stringResource(R.string.staff_you, member.displayName) else member.displayName,
                    style = MaterialTheme.typography.titleMedium,
                )
                listOfNotNull(member.email, member.phone).takeIf { it.isNotEmpty() }?.let { contact ->
                    Text(
                        contact.joinToString(" · "),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
            RoleMenu(model, member, enabled = !locked)
        }
        when {
            self -> {}

            state.lastOwner(member) -> {
                Text(stringResource(R.string.error_member_last_owner_protected), style = MaterialTheme.typography.bodySmall)
            }

            else -> {
                TextButton(
                    onClick = { model.askRemove(member) },
                    enabled = !LocalBusy.current && state.retryAt == null,
                    modifier = Modifier.testTag("staff-remove"),
                    colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                ) { Text(stringResource(R.string.staff_remove_button)) }
            }
        }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
    }
}

@Composable
private fun RoleMenu(
    model: StaffModel,
    member: WorkshopMemberDto,
    enabled: Boolean,
) {
    var open by remember { mutableStateOf(false) }
    val label = stringResource(member.role.labelRes())
    Box {
        TextButton(
            onClick = { open = true },
            enabled = enabled && !LocalBusy.current && model.state.retryAt == null,
            modifier = Modifier.testTag("staff-role"),
        ) { Text(label) }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            StaffForms.ROLES.forEach { role ->
                DropdownMenuItem(
                    text = { Text(stringResource(role.labelRes())) },
                    onClick = {
                        open = false
                        model.changeRole(member, role)
                    },
                    enabled = role != member.role,
                )
            }
        }
    }
}

@Composable
private fun DaysInput(
    label: Int,
    value: String,
    valid: Boolean,
    error: Int,
    tag: String,
    onChange: (String) -> Unit,
) {
    // The question sits above the field; a long floating label would wrap across the outline at large text sizes.
    Text(stringResource(label), style = MaterialTheme.typography.labelLarge)
    GarageTextField(
        value = value,
        onValueChange = { onChange(days(it)) },
        spec =
            FieldSpec(
                label = stringResource(R.string.jobs_fields_days),
                error = if (!valid) stringResource(error) else null,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Done),
            ),
        modifier = Modifier.testTag(tag),
    )
}

@Composable
internal fun AgeingSection(model: StaffModel) {
    val state = model.state
    val forms = state.forms
    Text(stringResource(R.string.staff_ageing_hint), style = MaterialTheme.typography.bodyMedium)
    DaysInput(R.string.staff_ageing_label, forms.ageing, forms.ageingValid, R.string.staff_ageing_range, "staff-ageing") {
        model.edit(forms.copy(ageing = it))
    }
    PrimaryButton(
        text = stringResource(R.string.staff_ageing_save),
        onClick = model::saveAgeing,
        modifier = Modifier.fillMaxWidth().testTag("staff-ageing-save"),
        enabled = forms.ageingValid && forms.ageingChanged(state.profile) && state.retryAt == null,
        inProgress = state.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
}

@Composable
internal fun DocumentDefaultsSection(model: StaffModel) {
    val state = model.state
    val forms = state.forms
    DaysInput(
        R.string.staff_doc_link_default_days,
        forms.linkDays,
        okDays(forms.linkDays),
        R.string.staff_doc_link_default_hint,
        "staff-link-days",
    ) { model.edit(forms.copy(linkDays = it)) }
    SwitchRow(
        text = stringResource(R.string.staff_doc_delete_after_delivery_default),
        checked = forms.deleteDefault,
        onCheckedChange = { model.edit(forms.copy(deleteDefault = it)) },
    )
    DaysInput(
        R.string.staff_doc_delete_after_delivery_days,
        forms.deleteDays,
        okDays(forms.deleteDays),
        R.string.staff_doc_delete_after_delivery_hint,
        "staff-delete-days",
    ) { model.edit(forms.copy(deleteDays = it)) }
    PrimaryButton(
        text = stringResource(R.string.staff_doc_settings_save),
        onClick = model::saveDocuments,
        modifier = Modifier.fillMaxWidth().testTag("staff-documents-save"),
        enabled = forms.documentsChanged(state.documents) && state.retryAt == null,
        inProgress = state.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
}

private fun okDays(text: String) = text.trim().toIntOrNull() in 1..60

/**
 * Digits only, without leading zeros, so "012" reads and compares as 12. Every limit has at most three digits, so a
 * fourth keeps an over-long entry out of range (and shown as an error) instead of trimming it into a valid number.
 */
internal fun days(typed: String) = typed.filter(Char::isDigit).trimStart('0').take(MAX_DAY_DIGITS)

private const val MAX_DAY_DIGITS = 4

@Composable
internal fun WorkSettingsSection(model: StaffModel) {
    val state = model.state
    val forms = state.forms
    DaysInput(
        R.string.work_approval_link_days,
        forms.approvalDays,
        forms.workValid,
        R.string.error_document_settings_invalid_approval_link_days,
        "staff-approval-days",
    ) { model.edit(forms.copy(approvalDays = it)) }
    SwitchRow(
        text = stringResource(R.string.work_hide_prices_from_mechanics),
        checked = forms.hidePrices,
        onCheckedChange = { model.edit(forms.copy(hidePrices = it)) },
    )
    PrimaryButton(
        text = stringResource(R.string.staff_ageing_save),
        onClick = model::saveWork,
        modifier = Modifier.fillMaxWidth().testTag("staff-work-save"),
        enabled = forms.workChanged(state.work) && state.retryAt == null,
        inProgress = state.busy,
        progressLabel = stringResource(R.string.app_loading),
    )
}

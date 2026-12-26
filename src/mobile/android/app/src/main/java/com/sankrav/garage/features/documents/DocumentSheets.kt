package com.sankrav.garage.features.documents

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.lifecycle.compose.LifecycleResumeEffect
import coil3.ImageLoader
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.documents.DocumentPreviewDto
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.PdfActions
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.FuelReading
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

@Composable
internal fun DocumentSheets(
    model: DocumentsModel,
    state: DocumentsState,
    images: ImageLoader,
) {
    when (val sheet = state.sheet) {
        is DocumentSheet.Preview -> PreviewSheet(model, sheet.preview, images)
        is DocumentSheet.Share -> ShareSheet(model, sheet.draft)
        is DocumentSheet.Created -> CreatedSheet(model, sheet.created)
        is DocumentSheet.Revoke -> RevokeDialog(model)
        null -> Unit
    }
}

/** The receipt as the customer will see it, rendered natively. Saving freezes exactly this revision and photo order. */
@Composable
private fun PreviewSheet(
    model: DocumentsModel,
    preview: DocumentPreviewDto,
    images: ImageLoader,
) {
    GarageSheet(onDismiss = model::dismissSheet, modifier = Modifier.testTag("receipt-preview-sheet")) {
        Text(stringResource(R.string.documents_intake_receipt_title), style = MaterialTheme.typography.headlineSmall)
        val cooling = statusBanners(model.state)
        NoticeBanner(stringResource(R.string.documents_not_an_invoice), Tone.Warning)
        ReceiptBody(preview)
        if (preview.photos.isNotEmpty()) {
            SectionHeader(stringResource(R.string.jobs_detail_tabs_photos))
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
                preview.photos.forEach { photo ->
                    AsyncImage(
                        model = imageUrl(photo.url),
                        imageLoader = images,
                        contentDescription = null,
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.width(Scale.hero).aspectRatio(1f).clip(Scale.tile),
                    )
                }
            }
        }
        PrimaryButton(
            text = stringResource(R.string.documents_save_version_button),
            onClick = model::saveReceipt,
            modifier = Modifier.fillMaxWidth().testTag("receipt-save"),
            enabled = !cooling,
            inProgress = model.state.busy,
            progressLabel = stringResource(R.string.app_loading),
        )
        Action(R.string.work_cancel, Style.Link, onClick = model::dismissSheet)
    }
}

@Composable
private fun ReceiptBody(preview: DocumentPreviewDto) {
    val content = preview.content
    val locale = LocalConfiguration.current.locales[0]
    val zone = content.workshop.timeZone
    Column(verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(content.workshop.name, style = MaterialTheme.typography.titleMedium)
        Text(content.workshop.address, style = MaterialTheme.typography.bodySmall)
        Text(content.workshop.phone, style = NumberType.small)
    }
    HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
    PlateBadge(content.vehicleRegistration)
    content.vehicleMakeModel?.let { Text(it, style = MaterialTheme.typography.bodyLarge) }
    Text(stringResource(R.string.jobs_job_number, content.jobNumber), style = NumberType.body)
    Text(stringResource(R.string.jobs_opened_at, WorkshopDates.formatStamp(content.jobOpenedAt.toString(), zone, locale)))
    content.expectedHandover?.let { Field(R.string.intake_expected_handover, WorkshopDates.formatDate(it, locale)) }
    Field(R.string.intake_customer_name, content.customerName)
    Field(R.string.intake_customer_phone, content.customerPhone)
    content.odometerKm?.let { Field(R.string.intake_odometer, stringResource(R.string.jobs_detail_odometer_value, it.toString())) }
    content.fuelLevel?.let { level ->
        val reading = stringResource(R.string.intake_fuel_step, level.toString())
        Field(R.string.intake_fuel, reading)
        FuelReading(level, reading)
    }
    content.roughEstimatePaise?.let { Field(R.string.intake_rough_estimate, MoneyMath.formatRupees(it)) }
    content.complaint?.let { Field(R.string.intake_complaint, it) }
    content.requestedWork?.let { Field(R.string.intake_requested_work, it) }
    content.belongings?.let { Field(R.string.intake_belongings, it) }
    content.existingDamage?.let { Field(R.string.intake_existing_damage, it) }
}

@Composable
private fun Field(
    label: Int,
    value: String,
) {
    Column {
        Text(stringResource(label), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodyLarge)
    }
}

/** Recipient, lifetime and deletion policy. The access code always goes by email, separately from the link. */
@Composable
private fun ShareSheet(
    model: DocumentsModel,
    draft: LinkDraft,
) {
    val links = model.links
    GarageSheet(
        onDismiss = model::dismissSheet,
        title = stringResource(R.string.documents_share_version_title, draft.version.version.toString()),
        modifier = Modifier.testTag("link-sheet"),
    ) {
        val cooling = statusBanners(model.state)
        if (draft.savedEmail == null) Text(stringResource(R.string.documents_no_email_hint), style = MaterialTheme.typography.bodyMedium)
        val badEmail = draft.email.isNotBlank() && !DocumentRules.validEmail(draft.email)
        GarageTextField(
            value = draft.email,
            onValueChange = { links.edit(draft.copy(email = it)) },
            spec =
                FieldSpec(
                    label = stringResource(R.string.documents_recipient_email),
                    error = if (badEmail) stringResource(R.string.error_invalid_email) else null,
                    keyboard = KeyboardOptions(keyboardType = KeyboardType.Email, imeAction = ImeAction.Next),
                ),
            modifier = Modifier.testTag("link-email"),
        )
        if (draft.emailChanged && model.detail?.workStatus?.workLocked == false) {
            SwitchRow(
                text = stringResource(R.string.documents_save_email_to_customer),
                checked = draft.saveToCustomer,
                onCheckedChange = { links.edit(draft.copy(saveToCustomer = it)) },
            )
        }
        DaysField(R.string.documents_link_lifetime_days, draft.days, "link-days") { links.edit(draft.copy(days = it)) }
        SwitchRow(
            text = stringResource(R.string.documents_delete_after_delivery),
            checked = draft.deleteAfterDelivery,
            onCheckedChange = { links.edit(draft.copy(deleteAfterDelivery = it)) },
        )
        if (draft.deleteAfterDelivery) {
            DaysField(R.string.documents_delete_after_delivery_days, draft.deleteDays, "link-delete-days") {
                links.edit(draft.copy(deleteDays = it))
            }
        }
        val noticeRes =
            if (draft.canUseWhatsApp) R.string.documents_code_by_whatsapp_or_email else R.string.documents_access_code_notice
        NoticeBanner(stringResource(noticeRes), Tone.Info)
        PrimaryButton(
            text = stringResource(R.string.documents_create_link_button),
            onClick = links::create,
            modifier = Modifier.fillMaxWidth().testTag("link-create"),
            enabled = draft.valid && !cooling,
            inProgress = model.state.busy,
            progressLabel = stringResource(R.string.app_loading),
        )
        Action(R.string.work_cancel, Style.Link, onClick = model::dismissSheet)
    }
}

@Composable
private fun DaysField(
    label: Int,
    value: String,
    tag: String,
    onChange: (String) -> Unit,
) {
    val invalid = !DocumentRules.validDays(value.trim().toIntOrNull())
    GarageTextField(
        value = value,
        onValueChange = { text -> onChange(text.filter(Char::isDigit).take(2)) },
        spec =
            FieldSpec(
                label = stringResource(label),
                error = if (invalid) stringResource(R.string.documents_days_range) else null,
                keyboard = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Done),
            ),
        modifier = Modifier.testTag(tag),
    )
}

/** The only place the URL appears. Share sends the URL alone; neither the PDF nor the code leaves the app. */
@Composable
private fun CreatedSheet(
    model: DocumentsModel,
    created: CreatedLink,
) {
    val context = LocalContext.current
    val links = model.links
    val chooser = stringResource(R.string.documents_open_share_sheet)
    LifecycleResumeEffect(created.token) {
        if (links.takeChooser(created.token) && !PdfActions.shareLink(context, created.link.url, chooser, created.token)) {
            links.shareFailed()
        }
        onPauseOrDispose { }
    }
    val label = stringResource(R.string.documents_share_link_button)
    GarageSheet(onDismiss = model::dismissSheet, title = chooser, modifier = Modifier.testTag("link-created")) {
        statusBanners(model.state)
        Text(created.link.recipientEmailMasked, style = MaterialTheme.typography.bodyLarge)
        val noticeText =
            when {
                created.link.linkSentByWhatsApp -> {
                    stringResource(R.string.documents_link_and_code_by_whatsapp, created.link.recipientEmailMasked)
                }

                DocumentRules.isSentByWhatsApp(created.link.recipientEmailMasked) -> {
                    stringResource(R.string.documents_code_by_whatsapp, created.link.recipientEmailMasked)
                }

                else -> {
                    stringResource(R.string.documents_access_code_notice)
                }
            }
        NoticeBanner(noticeText, if (created.link.linkSentByWhatsApp) Tone.Success else Tone.Warning)
        PrimaryButton(
            text = chooser,
            onClick = {
                val token = links.shareToken()
                if (token == null || !PdfActions.shareLink(context, created.link.url, chooser, token)) links.shareFailed()
            },
            modifier = Modifier.fillMaxWidth().testTag("link-share-phone"),
        )
        OutlinedButton(
            onClick = { links.copied(PdfActions.copyLink(context, label, created.link.url)) },
            enabled = !LocalBusy.current,
            modifier = Modifier.fillMaxWidth().testTag("link-copy"),
            shape = Scale.corner,
        ) { Text(stringResource(R.string.documents_copy_link)) }
        Action(R.string.app_close, Style.Link, onClick = model::dismissSheet)
    }
}

@Composable
private fun RevokeDialog(model: DocumentsModel) {
    ConfirmDialog(
        text =
            ConfirmText(
                title = stringResource(R.string.documents_revoke_title),
                body = stringResource(R.string.documents_revoke_warning),
                confirm = stringResource(R.string.documents_revoke_confirm),
                dismiss = stringResource(R.string.work_cancel),
            ),
        onConfirm = model.links::revoke,
        onDismiss = model::dismissSheet,
    )
}

/**
 * The model's notice, error and Retry-After countdown. An open sheet repeats them, since its scrim hides the screen's.
 * Returns true while the server's cooldown lasts.
 */
@Composable
internal fun statusBanners(state: DocumentsState): Boolean {
    state.notice?.let { notice ->
        val text = state.noticeArg?.let { stringResource(notice, it) } ?: stringResource(notice)
        NoticeBanner(text, Tone.Success)
    }
    state.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
    return retryCountdown(state.retryAt)
}

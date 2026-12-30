package com.sankrav.garage.features.documents

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import coil3.ImageLoader
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.ui.ConfirmDialog
import com.sankrav.garage.core.ui.ConfirmText
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.OptionSheet
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors
import java.util.Locale

/** Create an intake receipt: language, lazy horizontal photo strip, then native preview/share actions. */
@Composable
internal fun ReceiptSection(
    model: DocumentsModel,
    state: DocumentsState,
    images: ImageLoader,
    waitingPhotos: Int?,
    openPhotos: () -> Unit,
) {
    val receipt = state.receipt ?: return
    if (!model.desk) return
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth().testTag("receipt-section"),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(
            Modifier.fillMaxWidth().padding(start = Scale.field, top = Scale.xs, end = Scale.field, bottom = Scale.field),
            verticalArrangement = Arrangement.spacedBy(Scale.xs),
        ) {
            ReceiptHeader(receipt.language, model)
            if (!model.canCreate) {
                Text(stringResource(R.string.documents_receipt_locked), color = scheme.onSurfaceVariant)
                return@Column
            }
            if (state.photos.isNotEmpty()) {
                PhotoChooser(model, state, images)
            } else if (waitingPhotos == 0 && model.detail?.workStatus?.workLocked == false) {
                EmptyPhotos(openPhotos)
            }
            PendingPhotos(waitingPhotos)
            Box(Modifier.fillMaxWidth().padding(top = Scale.sm)) {
                ReceiptActions(model, state, waitingPhotos)
            }
        }
    }
}

@Composable
private fun ReceiptHeader(
    language: String,
    model: DocumentsModel,
) {
    var hint by remember { mutableStateOf(false) }
    FlowRow(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                stringResource(R.string.documents_intake_receipt_title),
                modifier = Modifier.weight(1f, fill = false),
                style = MaterialTheme.typography.titleSmall,
            )
            Box {
                IconButton(onClick = { hint = true }, modifier = Modifier.testTag("receipt-info")) {
                    Icon(
                        painterResource(R.drawable.ic_work_info),
                        stringResource(R.string.documents_not_an_invoice),
                        Modifier.size(Scale.iconSm),
                    )
                }
                DropdownMenu(expanded = hint, onDismissRequest = { hint = false }) {
                    Text(
                        stringResource(R.string.documents_not_an_invoice),
                        modifier = Modifier.padding(horizontal = Scale.field, vertical = Scale.xs),
                        style = MaterialTheme.typography.bodyMedium,
                    )
                }
            }
        }
        if (model.canCreate) LanguagePicker(language, model::setLanguage)
    }
}

@Composable
private fun EmptyPhotos(openPhotos: () -> Unit) {
    val colors = toneColors(Tone.Warning)
    Surface(shape = Scale.corner, color = colors.container, contentColor = colors.content) {
        Row(Modifier.fillMaxWidth().padding(start = Scale.field), verticalAlignment = Alignment.CenterVertically) {
            Icon(painterResource(R.drawable.ic_photo_camera), null, Modifier.size(Scale.iconSm))
            Text(
                stringResource(R.string.photos_empty),
                Modifier.weight(1f).padding(start = Scale.sm),
                style = MaterialTheme.typography.bodySmall,
            )
            TextButton(onClick = openPhotos, modifier = Modifier.testTag("receipt-add-photo")) {
                Icon(painterResource(R.drawable.ic_add), null, Modifier.size(Scale.iconSm))
                Text(stringResource(R.string.photos_add), style = MaterialTheme.typography.labelLarge)
            }
        }
    }
}

@Composable
private fun PendingPhotos(waitingPhotos: Int?) {
    val scheme = MaterialTheme.colorScheme
    val waiting = waitingPhotos ?: 0
    if (waiting > 0) {
        Text(
            stringResource(
                R.string.ui_count,
                stringResource(R.string.jobs_detail_tabs_photos_waiting, waiting.toString()),
                stringResource(R.string.photos_state_waiting),
            ),
            style = MaterialTheme.typography.bodySmall,
            color = scheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun ReceiptActions(
    model: DocumentsModel,
    state: DocumentsState,
    waitingPhotos: Int?,
) {
    val hasQuickShare = model.firstReceipt && model.detail?.intake?.roughEstimatePaise != null
    val stacked = LocalDensity.current.fontScale > 1.3f
    if (!hasQuickShare) {
        PrimaryButton(
            text = stringResource(R.string.documents_preview_button),
            onClick = model::preview,
            modifier = Modifier.fillMaxWidth().testTag("receipt-preview"),
            enabled = state.writeable,
        )
        return
    }
    var confirm by rememberSaveable(model.detail?.id, model.detail?.customerEmail, model.detail?.customerPhone) { mutableStateOf(false) }
    if (confirm && state.writeable && waitingPhotos == 0) {
        ReceiptSharePrompt(model) { confirm = false }
    }
    val preview: @Composable (Modifier) -> Unit = { mod ->
        OutlinedButton(
            onClick = model::preview,
            enabled = state.writeable && !LocalBusy.current,
            modifier = mod.heightIn(min = Scale.control).testTag("receipt-preview"),
            shape = Scale.corner,
            border = BorderStroke(Scale.stroke, MaterialTheme.colorScheme.outlineVariant),
            contentPadding = PaddingValues(horizontal = Scale.field, vertical = Scale.sm),
        ) {
            Icon(painterResource(R.drawable.ic_visibility), null, Modifier.size(Scale.iconSm))
            Text(
                stringResource(R.string.documents_preview_button),
                Modifier.padding(start = Scale.xs),
            )
        }
    }
    val share: @Composable (Modifier) -> Unit = { mod ->
        PrimaryButton(
            text = stringResource(R.string.documents_share_short),
            onClick = { confirm = true },
            enabled = state.writeable && waitingPhotos == 0,
            modifier = mod.testTag("share-intake"),
        )
    }
    if (stacked) {
        Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            preview(Modifier.fillMaxWidth())
            share(Modifier.fillMaxWidth())
        }
    } else {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            preview(Modifier.weight(1f))
            share(Modifier.weight(1.2f))
        }
    }
}

@Composable
private fun ReceiptSharePrompt(
    model: DocumentsModel,
    close: () -> Unit,
) {
    val job = model.detail ?: return
    val contact = listOfNotNull(job.customerName, job.customerPhone, job.customerEmail?.takeIf(DocumentRules::validEmail))
    ConfirmDialog(
        text =
            ConfirmText(
                title = stringResource(R.string.intake_share_receipt),
                body = contact.joinToString("\n") + "\n\n" + stringResource(R.string.documents_code_by_whatsapp_or_email),
                confirm = stringResource(R.string.documents_share_short),
                dismiss = stringResource(R.string.intake_cancel),
            ),
        onConfirm = {
            close()
            model.shareReceipt()
        },
        onDismiss = close,
        destructive = false,
    )
}

@Composable
private fun LanguagePicker(
    selected: String,
    onSelect: (String) -> Unit,
) {
    var open by remember { mutableStateOf(false) }
    val title = stringResource(R.string.documents_language_label)
    val current = languageName(selected)
    val spoken = stringResource(R.string.ui_count, title, current)
    TextButton(
        onClick = { open = true },
        enabled = !LocalBusy.current,
        modifier = Modifier.semantics { contentDescription = spoken }.testTag("receipt-language"),
        contentPadding = PaddingValues(horizontal = Scale.xs),
    ) {
        Text(current, style = MaterialTheme.typography.labelLarge)
        Icon(painterResource(R.drawable.ic_expand_more), null, Modifier.size(Scale.iconSm))
    }
    if (open) {
        OptionSheet(
            title = title,
            options = DocumentRules.SUPPORTED_LANGUAGES,
            selected = selected,
            label = ::languageName,
            onSelect = {
                onSelect(it)
                open = false
            },
            onDismiss = { open = false },
        )
    }
}

/** The language's own name, as in Preferences. */
internal fun languageName(tag: String): String = Locale.forLanguageTag(tag).let { it.getDisplayLanguage(it) }

private class PhotoRetry(
    val ended: Int,
    val onError: (String) -> Boolean,
    val onRetry: (String) -> Boolean,
)

@Composable
private fun PhotoChooser(
    model: DocumentsModel,
    state: DocumentsState,
    images: ImageLoader,
) {
    val photos = state.photos
    val selected = state.receipt?.selected.orEmpty()
    val scheme = MaterialTheme.colorScheme
    Text(
        stringResource(R.string.documents_choose_photos, selected.size.toString(), photos.size.toString()),
        style = MaterialTheme.typography.bodySmall,
        color = scheme.onSurfaceVariant,
    )
    val retry = PhotoRetry(state.photoRenewalEnded, model.photos::renew, model.photos::retry)
    LazyRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Scale.sm),
    ) {
        items(photos, key = { it.id }) { photo ->
            val position = selected.indexOf(photo.id)
            PhotoChoice(photo, if (position >= 0) position + 1 else null, images, retry) { model.togglePhoto(photo.id) }
        }
    }
}

/** A thumbnail that toggles. Expired links renew once; failed or cancelled renewals offer an explicit Retry action. */
@Composable
private fun PhotoChoice(
    photo: JobPhotoDto,
    position: Int?,
    images: ImageLoader,
    retry: PhotoRetry,
    onToggle: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val url = remember(photo.previewUrl) { imageUrl(photo.previewUrl) }
    var failed by remember(url) { mutableStateOf(false) }
    var waitingRenewal by remember(url) { mutableStateOf(false) }
    var attempt by remember(url) { mutableIntStateOf(0) }
    LaunchedEffect(retry.ended) {
        if (waitingRenewal) {
            waitingRenewal = false
            failed = true
        }
    }
    val description =
        if (position != null) {
            stringResource(R.string.documents_photo_position, position.toString())
        } else {
            stringResource(R.string.documents_photo_unselected)
        }
    val onRetryClick: () -> Unit = {
        failed = false
        if (url != null && retry.onRetry(url)) waitingRenewal = true else attempt += 1
    }
    Box(
        modifier =
            Modifier
                .size(Scale.railSlim)
                .clip(Scale.tile)
                .background(scheme.surfaceContainerLow)
                .border(
                    if (position != null) Scale.strokeStrong * 2 else Scale.stroke,
                    if (position != null) scheme.primary else scheme.outlineVariant,
                    Scale.tile,
                ).toggleable(position != null, enabled = !LocalBusy.current, role = Role.Checkbox, onValueChange = { onToggle() })
                .semantics { stateDescription = description }
                .testTag("receipt-photo"),
        contentAlignment = Alignment.Center,
    ) {
        when {
            failed -> {
                TextButton(onClick = onRetryClick, enabled = !LocalBusy.current, contentPadding = PaddingValues(Scale.xs)) {
                    Text(stringResource(R.string.photos_retry), style = MaterialTheme.typography.labelSmall)
                }
            }

            waitingRenewal -> {
                CircularProgressIndicator(Modifier.size(Scale.iconSm), strokeWidth = Scale.strokeStrong)
            }

            else -> {
                androidx.compose.runtime.key(attempt) {
                    AsyncImage(
                        model = url,
                        imageLoader = images,
                        contentDescription = null,
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.matchParentSize(),
                        onError = { if (url != null && retry.onError(url)) waitingRenewal = true else failed = true },
                    )
                }
            }
        }
        if (position != null) {
            Surface(Modifier.align(Alignment.TopStart).padding(Scale.xs), shape = Scale.pill, color = scheme.primary) {
                Text(position.toString(), Modifier.padding(horizontal = Scale.sm), style = NumberType.small, color = scheme.onPrimary)
            }
        }
    }
}

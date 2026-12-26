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
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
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
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import coil3.ImageLoader
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.documents.DocumentKind
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentVersionDto
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.OptionSheet
import com.sankrav.garage.core.ui.PrimaryButton
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import java.util.Locale

/** Create an intake receipt: language, lazy horizontal photo strip, then native preview/share actions. */
@Composable
internal fun ReceiptSection(
    model: DocumentsModel,
    state: DocumentsState,
    images: ImageLoader,
    waitingPhotos: Int?,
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
        Column(Modifier.fillMaxWidth().padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            FlowRow(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalArrangement = Arrangement.spacedBy(Scale.xs),
                itemVerticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    stringResource(R.string.documents_intake_receipt_title),
                    style = MaterialTheme.typography.titleMedium,
                    color = scheme.onSurface,
                )
                Text(
                    stringResource(R.string.documents_not_an_invoice),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
            }
            if (!model.canCreate) {
                Text(stringResource(R.string.documents_receipt_locked), color = scheme.onSurfaceVariant)
                return@Column
            }
            LanguagePicker(receipt.language, model::setLanguage)
            PhotoChooser(model, state, images)
            if (model.firstReceipt) FirstReceiptNote(model, waitingPhotos)
            ReceiptActions(model, state, waitingPhotos)
        }
    }
}

@Composable
private fun FirstReceiptNote(
    model: DocumentsModel,
    waitingPhotos: Int?,
) {
    val scheme = MaterialTheme.colorScheme
    model.detail?.intake?.roughEstimatePaise?.let { paise ->
        Surface(Modifier.fillMaxWidth(), shape = Scale.tile, color = scheme.surfaceContainerLow) {
            Column(Modifier.padding(Scale.field), verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
                Text(
                    stringResource(R.string.ui_count, stringResource(R.string.intake_rough_estimate), MoneyMath.formatRupees(paise)),
                    style = NumberType.small,
                    color = scheme.onSurface,
                )
                model.detail?.customerEmail?.takeIf(DocumentRules::validEmail)?.let { email ->
                    Text(email, style = MaterialTheme.typography.bodySmall, color = scheme.onSurfaceVariant)
                }
                Text(
                    stringResource(R.string.documents_code_by_whatsapp_or_email),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
            }
        }
    }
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
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
    val share: @Composable (Modifier) -> Unit = { mod ->
        PrimaryButton(
            text = stringResource(R.string.intake_share_receipt),
            onClick = model::shareReceipt,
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
private fun LanguagePicker(
    selected: String,
    onSelect: (String) -> Unit,
) {
    var open by remember { mutableStateOf(false) }
    val title = stringResource(R.string.documents_language_label)
    val current = languageName(selected)
    val spoken = stringResource(R.string.ui_count, title, current)
    val scheme = MaterialTheme.colorScheme
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        Text(title, style = MaterialTheme.typography.labelMedium, color = scheme.onSurface)
        Surface(
            onClick = { open = true },
            enabled = !LocalBusy.current,
            modifier =
                Modifier
                    .fillMaxWidth()
                    .heightIn(min = Scale.control)
                    .semantics { contentDescription = spoken }
                    .testTag("receipt-language"),
            shape = Scale.tile,
            color = scheme.surfaceContainerLowest,
            border = BorderStroke(Scale.stroke, scheme.outlineVariant),
        ) {
            Row(
                Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.field),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(current, style = MaterialTheme.typography.bodyLarge, color = scheme.onSurface)
                Icon(
                    painterResource(R.drawable.ic_expand_more),
                    contentDescription = null,
                    modifier = Modifier.size(Scale.icon),
                    tint = scheme.onSurfaceVariant,
                )
            }
        }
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
    if (photos.isEmpty()) {
        Text(stringResource(R.string.documents_no_photos_yet), style = MaterialTheme.typography.bodySmall, color = scheme.onSurfaceVariant)
        return
    }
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

@Composable
internal fun kindTitle(kind: DocumentKind): String =
    stringResource(
        when (kind) {
            DocumentKind.Estimate -> R.string.documents_kind_estimate
            DocumentKind.Completion -> R.string.documents_kind_completion
            DocumentKind.Intake, DocumentKind.Unknown -> R.string.documents_kind_intake
        },
    )

/** One frozen version: what it is, who froze it and when, PDF readiness, then its links. */
@Composable
internal fun VersionRow(
    model: DocumentsModel,
    state: DocumentsState,
    version: DocumentVersionDto,
) {
    val zone = model.detail?.timeZone ?: "Asia/Kolkata"
    val locale = LocalConfiguration.current.locales[0]
    val stamp = WorkshopDates.formatStamp(version.createdAt.toString(), zone, locale)
    val scheme = MaterialTheme.colorScheme
    val title =
        stringResource(
            R.string.ui_count,
            kindTitle(version.kind),
            stringResource(R.string.documents_version_badge, version.version.toString()),
        )
    Surface(
        Modifier.fillMaxWidth().testTag("version-" + version.version),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth().padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.field)) {
            Column(verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
                Text(title, style = MaterialTheme.typography.titleMedium, color = scheme.onSurface)
                Text(
                    stringResource(
                        R.string.ui_count,
                        languageName(version.language),
                        stringResource(R.string.jobs_detail_by_at, version.createdByName, stamp),
                    ),
                    style = MaterialTheme.typography.bodySmall,
                    color = scheme.onSurfaceVariant,
                )
            }
            version.links.forEach { link -> LinkRow(model, link, zone, version.kind) }
            PdfActionsRow(model, state, version)
        }
    }
}

@Composable
private fun PdfActionsRow(
    model: DocumentsModel,
    state: DocumentsState,
    version: DocumentVersionDto,
) {
    val preparing = !version.pdfReady || version.id in state.preparing
    if (preparing) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            CircularProgressIndicator(Modifier.size(Scale.iconSm), strokeWidth = Scale.strokeStrong)
            Text(stringResource(R.string.documents_pdf_preparing), style = MaterialTheme.typography.bodySmall)
        }
    }
    if (!model.desk) return
    val idle = !LocalBusy.current && state.retryAt == null
    val downloading = state.downloading == version.id
    val scheme = MaterialTheme.colorScheme
    val stacked = LocalDensity.current.fontScale > 1.3f
    val openPdf: @Composable (Modifier) -> Unit = { mod ->
        OutlinedButton(
            onClick = { model.openPdf(version, print = false) },
            enabled = idle,
            modifier = mod.heightIn(min = Scale.target).testTag("pdf-open"),
            shape = Scale.corner,
            border = BorderStroke(Scale.stroke, scheme.outlineVariant),
            contentPadding = PaddingValues(horizontal = Scale.sm, vertical = Scale.sm),
        ) {
            Text(
                stringResource(if (downloading) R.string.app_loading else R.string.documents_open_pdf),
                color = scheme.onSurface,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
    val shareLink: @Composable (Modifier) -> Unit = { mod ->
        FilledTonalButton(
            onClick = { model.links.open(version) },
            enabled = idle,
            modifier = mod.heightIn(min = Scale.target).testTag("link-share"),
            shape = Scale.corner,
            contentPadding = PaddingValues(horizontal = Scale.sm, vertical = Scale.sm),
        ) {
            Text(stringResource(R.string.documents_share_link_button), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        if (stacked) {
            openPdf(Modifier.fillMaxWidth())
            shareLink(Modifier.fillMaxWidth())
        } else {
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
                openPdf(Modifier.weight(1f))
                shareLink(Modifier.weight(1f))
            }
        }
        FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            TextButton(onClick = { model.openPdf(version, print = true) }, enabled = idle && version.pdfReady) {
                Text(stringResource(R.string.documents_print_pdf))
            }
        }
    }
}

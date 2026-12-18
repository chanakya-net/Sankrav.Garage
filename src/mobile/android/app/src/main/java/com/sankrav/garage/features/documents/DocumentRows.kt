package com.sankrav.garage.features.documents

import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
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
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Scale
import java.util.Locale

/** Create an intake receipt: language, the saved photos in the order staff pick them, then a native preview. */
@Composable
internal fun ReceiptSection(
    model: DocumentsModel,
    state: DocumentsState,
    images: ImageLoader,
    waitingPhotos: Int,
) {
    val receipt = state.receipt ?: return
    if (!model.desk) return
    Column(Modifier.fillMaxWidth().testTag("receipt-section"), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
        SectionHeader(stringResource(R.string.documents_intake_receipt_title))
        if (!model.canCreate) {
            Text(stringResource(R.string.documents_receipt_locked), color = MaterialTheme.colorScheme.onSurfaceVariant)
            return@Column
        }
        if (model.firstReceipt) {
            FirstReceipt(model, state, waitingPhotos)
        }
        LanguagePicker(receipt.language, model::setLanguage)
        PhotoChooser(state.photos, receipt.selected, images, model::togglePhoto)
        PrimaryButton(
            text = stringResource(R.string.documents_preview_button),
            onClick = model::preview,
            modifier = Modifier.fillMaxWidth().testTag("receipt-preview"),
            enabled = state.writeable,
        )
    }
}

@Composable
private fun FirstReceipt(
    model: DocumentsModel,
    state: DocumentsState,
    waitingPhotos: Int,
) {
    model.detail?.intake?.roughEstimatePaise?.let {
        Text(stringResource(R.string.intake_rough_estimate) + " · " + MoneyMath.formatRupees(it))
        model.detail?.customerEmail?.takeIf(DocumentRules::validEmail)?.let { email ->
            Text(email, style = MaterialTheme.typography.bodyMedium)
            Text(stringResource(R.string.documents_access_code_notice), style = MaterialTheme.typography.bodySmall)
        }
        PrimaryButton(
            text = stringResource(R.string.intake_share_receipt),
            onClick = model::shareReceipt,
            enabled = state.writeable && waitingPhotos == 0,
            modifier = Modifier.fillMaxWidth().testTag("share-intake"),
        )
    }
    if (waitingPhotos > 0) {
        Text(stringResource(R.string.jobs_detail_tabs_photos_waiting, waitingPhotos.toString()))
        Text(stringResource(R.string.photos_state_waiting))
    }
}

@Composable
private fun LanguagePicker(
    selected: String,
    onSelect: (String) -> Unit,
) {
    var open by remember { mutableStateOf(false) }
    val title = stringResource(R.string.documents_language_label)
    OutlinedButton(
        onClick = { open = true },
        enabled = !LocalBusy.current,
        modifier = Modifier.fillMaxWidth().testTag("receipt-language"),
        shape = Scale.corner,
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(languageName(selected), style = MaterialTheme.typography.bodyLarge)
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

@Composable
private fun PhotoChooser(
    photos: List<JobPhotoDto>,
    selected: List<String>,
    images: ImageLoader,
    onToggle: (String) -> Unit,
) {
    if (photos.isEmpty()) {
        Text(stringResource(R.string.documents_no_photos_yet), color = MaterialTheme.colorScheme.onSurfaceVariant)
        return
    }
    Text(
        stringResource(R.string.documents_choose_photos, selected.size.toString(), photos.size.toString()),
        style = MaterialTheme.typography.bodyMedium,
    )
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
        photos.forEach { photo ->
            val position = selected.indexOf(photo.id)
            PhotoChoice(photo, if (position >= 0) position + 1 else null, images) { onToggle(photo.id) }
        }
    }
}

/** A thumbnail that toggles. Its order on the receipt shows as a number; unselected photos are plainly unmarked. */
@Composable
private fun PhotoChoice(
    photo: JobPhotoDto,
    position: Int?,
    images: ImageLoader,
    onToggle: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val description =
        if (position != null) {
            stringResource(R.string.documents_photo_position, position.toString())
        } else {
            stringResource(R.string.documents_photo_unselected)
        }
    Box(
        Modifier
            .size(Scale.hero)
            .clip(Scale.tile)
            .border(
                if (position != null) Scale.strokeStrong * 2 else Scale.stroke,
                if (position != null) scheme.primary else scheme.outlineVariant,
                Scale.tile,
            ).toggleable(position != null, enabled = !LocalBusy.current, role = Role.Checkbox, onValueChange = { onToggle() })
            .semantics { stateDescription = description }
            .testTag("receipt-photo"),
    ) {
        AsyncImage(
            model = imageUrl(photo.previewUrl),
            imageLoader = images,
            contentDescription = null,
            contentScale = ContentScale.Crop,
            modifier = Modifier.matchParentSize(),
        )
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
    Column(Modifier.fillMaxWidth().testTag("version-" + version.version), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Scale.sm)) {
            Text(kindTitle(version.kind), Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
            Text(stringResource(R.string.documents_version_badge, version.version.toString()), style = NumberType.title)
        }
        Text(
            stringResource(R.string.jobs_detail_by_at, version.createdByName, stamp) + " · " + languageName(version.language),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        PdfActionsRow(model, state, version)
        version.links.forEach { link -> LinkRow(model, link, zone) }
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
    // A server cooldown refuses every request, so the actions wait for the countdown to end.
    val idle = !LocalBusy.current && state.retryAt == null
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Scale.sm), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
        val downloading = state.downloading == version.id
        FilledTonalButton(
            onClick = { model.openPdf(version, print = false) },
            enabled = idle,
            modifier = Modifier.testTag("pdf-open"),
        ) { Text(stringResource(if (downloading) R.string.app_loading else R.string.documents_open_pdf)) }
        TextButton(onClick = { model.openPdf(version, print = true) }, enabled = idle && version.pdfReady) {
            Text(stringResource(R.string.documents_print_pdf))
        }
        TextButton(onClick = { model.links.open(version) }, enabled = idle, modifier = Modifier.testTag("link-share")) {
            Text(stringResource(R.string.documents_share_link_button))
        }
    }
}

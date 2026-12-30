package com.sankrav.garage.features.documents

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.documents.DocumentKind
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentVersionDto
import com.sankrav.garage.core.text.WorkshopDates
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.theme.Scale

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
        Column(Modifier.fillMaxWidth().padding(Scale.field), verticalArrangement = Arrangement.spacedBy(Scale.xs)) {
            Column(verticalArrangement = Arrangement.spacedBy(Scale.pillPad)) {
                Text(title, style = MaterialTheme.typography.titleMedium, color = scheme.onSurface)
                val byline = stringResource(R.string.ui_count, version.createdByName, stamp)
                val default = DocumentRules.language(state.documents?.defaultLanguage)
                Text(
                    if (version.language.equals(default, ignoreCase = true)) {
                        byline
                    } else {
                        stringResource(R.string.ui_count, languageName(version.language), byline)
                    },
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
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        PdfAction("pdf-open", R.drawable.ic_document_pdf, if (downloading) R.string.app_loading else R.string.documents_open_pdf, idle) {
            model.openPdf(version, print = false)
        }
        PdfAction("link-share", R.drawable.ic_document_share, R.string.documents_share_link_button, idle) {
            model.links.open(version)
        }
        PdfAction("pdf-print", R.drawable.ic_document_print, R.string.documents_print_pdf, idle && version.pdfReady) {
            model.openPdf(version, print = true)
        }
    }
}

@Composable
private fun PdfAction(
    tag: String,
    icon: Int,
    label: Int,
    enabled: Boolean,
    action: () -> Unit,
) {
    TextButton(
        onClick = action,
        enabled = enabled,
        modifier = Modifier.testTag(tag),
        contentPadding = PaddingValues(horizontal = Scale.xs),
    ) {
        Icon(painterResource(icon), null, Modifier.size(Scale.iconSm))
        Text(stringResource(label), Modifier.padding(start = Scale.xs), style = MaterialTheme.typography.labelLarge)
    }
}

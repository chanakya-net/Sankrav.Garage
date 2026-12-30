package com.sankrav.garage.features.documents

import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.documents.CreatedLinkDto
import com.sankrav.garage.core.documents.DocumentLinkDto
import com.sankrav.garage.core.documents.DocumentPreviewDto
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.DocumentVersionDto
import com.sankrav.garage.core.documents.JobDocumentsDto
import com.sankrav.garage.core.photos.JobPhotoDto
import java.io.File
import java.time.Instant

/** What the jobs feature supplies: reload the job and its work contact flags after a customer email change. */
internal class DocumentsHost(
    val refreshJob: () -> Unit,
    val applyDetail: (JobDetailDto) -> Unit,
    val lost: () -> Unit,
    val customerChanged: () -> Unit,
    val openPhotos: () -> Unit = {},
)

/** The receipt being prepared. [selected] keeps the order staff chose; preview and save send exactly this order. */
internal data class ReceiptDraft(
    val language: String,
    val selected: List<String>,
)

/** The share form. Days stay as typed text so a blank field is never mistaken for zero. */
internal data class LinkDraft(
    val version: DocumentVersionDto,
    val email: String,
    val savedEmail: String?,
    val saveToCustomer: Boolean,
    val days: String,
    val deleteAfterDelivery: Boolean,
    val deleteDays: String,
) {
    /** Approved WhatsApp wording names the vehicle intake, so other documents still require an email. */
    val canUseWhatsApp get() = version.kind == com.sankrav.garage.core.documents.DocumentKind.Intake
    val emailChanged get() = email.trim().isNotEmpty() && !email.trim().equals(savedEmail.orEmpty(), ignoreCase = true)
    val emailValid get() = if (canUseWhatsApp && email.isBlank()) true else DocumentRules.validEmail(email)
    val valid
        get() =
            emailValid &&
                DocumentRules.validDays(days.trim().toIntOrNull()) &&
                (!deleteAfterDelivery || DocumentRules.validDays(deleteDays.trim().toIntOrNull()))

    override fun toString() = "LinkDraft(redacted)"
}

/** A created link. The URL lives only here, in memory, until the sheet closes or the workspace changes. */
internal data class CreatedLink(
    val version: DocumentVersionDto,
    val link: CreatedLinkDto,
    val token: String,
    val recorded: Set<String> = emptySet(),
    val launchChooser: Boolean = false,
) {
    override fun toString() = "CreatedLink(redacted)"
}

internal sealed interface DocumentSheet {
    data class Preview(
        val preview: DocumentPreviewDto,
        val draft: ReceiptDraft,
    ) : DocumentSheet

    data class Share(
        val draft: LinkDraft,
    ) : DocumentSheet

    data class Created(
        val created: CreatedLink,
    ) : DocumentSheet

    data class Revoke(
        val link: DocumentLinkDto,
    ) : DocumentSheet
}

/** A downloaded PDF waiting for the view to hand it to the viewer or the print service exactly once. */
internal data class PdfHandoff(
    val id: Long,
    val file: File,
    val title: String,
    val print: Boolean,
)

internal data class DocumentsState(
    val documents: JobDocumentsDto? = null,
    val photos: List<JobPhotoDto> = emptyList(),
    val receipt: ReceiptDraft? = null,
    val sheet: DocumentSheet? = null,
    val pending: List<PendingOperation> = emptyList(),
    val busy: Boolean = false,
    val loadFailed: Boolean = false,
    val error: Int? = null,
    val notice: Int? = null,
    val noticeArg: String? = null,
    val retryAt: Instant? = null,
    val downloading: String? = null,
    val preparing: Set<String> = emptySet(),
    val handoff: PdfHandoff? = null,
    val reconcileLinks: Boolean = false,
    val photoRenewalEnded: Int = 0,
) {
    val writeable get() = !busy && retryAt == null && pending.isEmpty() && !loadFailed

    /** The preview, share and created-link sheets render the status themselves; the revoke dialog does not. */
    val sheetShowsStatus get() = sheet != null && sheet !is DocumentSheet.Revoke
}

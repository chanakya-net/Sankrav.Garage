package com.sankrav.garage.core.documents

import com.sankrav.garage.core.api.InstantSerializer
import com.sankrav.garage.core.api.LocalDateSerializer
import com.sankrav.garage.core.api.TolerantEnumSerializer
import kotlinx.serialization.Serializable
import java.time.Instant
import java.time.LocalDate

@Serializable(with = DocumentKindSerializer::class)
internal enum class DocumentKind {
    Intake,
    Estimate,
    Completion,
    Unknown,
}

internal object DocumentKindSerializer : TolerantEnumSerializer<DocumentKind>("DocumentKind", DocumentKind.entries, DocumentKind.Unknown)

@Serializable(with = CodeEmailSerializer::class)
internal enum class CodeEmailStatus {
    Queued,
    Sent,
    Failed,
    Unknown,
}

internal object CodeEmailSerializer : TolerantEnumSerializer<CodeEmailStatus>("CodeEmail", CodeEmailStatus.entries, CodeEmailStatus.Unknown)

@Serializable(with = LinkEndSerializer::class)
internal enum class LinkEndReason {
    Expired,
    Delivered,
    Revoked,
    Unknown,
}

internal object LinkEndSerializer : TolerantEnumSerializer<LinkEndReason>("LinkEnd", LinkEndReason.entries, LinkEndReason.Unknown)

@Serializable
internal data class DocumentSettingsDto(
    val linkDefaultDays: Int,
    val deleteAfterDeliveryDefault: Boolean,
    val deleteAfterDeliveryDays: Int,
)

/** A customer link as listed for staff. The URL and access code are never part of this projection. */
@Serializable
internal data class DocumentLinkDto(
    val id: String,
    val documentId: String,
    val recipientEmailMasked: String,
    val codeEmailStatus: CodeEmailStatus,
    @Serializable(with = InstantSerializer::class)
    val codeSentAt: Instant? = null,
    val isLocked: Boolean = false,
    val lockedUntilResend: Boolean = false,
    @Serializable(with = InstantSerializer::class)
    val lockedUntil: Instant? = null,
    @Serializable(with = InstantSerializer::class)
    val expiresAt: Instant,
    val deleteAfterDeliveryDays: Int? = null,
    @Serializable(with = InstantSerializer::class)
    val endsAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val revokedAt: Instant? = null,
    @Serializable(with = InstantSerializer::class)
    val endedAt: Instant? = null,
    val endReason: LinkEndReason? = null,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    val createdByName: String,
) {
    override fun toString() = "DocumentLinkDto(redacted)"
}

/** A frozen version. Content bodies are deliberately not decoded: the list shows metadata and the PDF holds the rest. */
@Serializable
internal data class DocumentVersionDto(
    val id: String,
    val jobId: String,
    val kind: DocumentKind,
    val version: Int,
    val language: String,
    val photoCount: Int = 0,
    val pdfReady: Boolean = false,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    val createdByName: String,
    val links: List<DocumentLinkDto> = emptyList(),
) {
    override fun toString() = "DocumentVersionDto($kind, v$version)"
}

@Serializable
internal data class JobDocumentsDto(
    val jobId: String,
    val defaultLanguage: String,
    val linkDefaults: DocumentSettingsDto,
    val versions: List<DocumentVersionDto> = emptyList(),
)

@Serializable
internal data class ReceiptWorkshopDto(
    val name: String,
    val phone: String,
    val address: String,
    val timeZone: String,
)

@Serializable
internal data class ReceiptContentDto(
    val workshop: ReceiptWorkshopDto,
    val jobNumber: String,
    @Serializable(with = InstantSerializer::class)
    val jobOpenedAt: Instant,
    @Serializable(with = LocalDateSerializer::class)
    val expectedHandover: LocalDate? = null,
    val customerName: String,
    val customerPhone: String,
    val vehicleRegistration: String,
    val vehicleMakeModel: String? = null,
    val odometerKm: Int? = null,
    val fuelLevel: Int? = null,
    val complaint: String? = null,
    val requestedWork: String? = null,
    val belongings: String? = null,
    val existingDamage: String? = null,
    val roughEstimatePaise: Long? = null,
) {
    override fun toString() = "ReceiptContentDto(redacted)"
}

@Serializable
internal data class PreviewPhotoDto(
    val sourcePhotoId: String,
    val kind: String,
    @Serializable(with = InstantSerializer::class)
    val takenAt: Instant,
    val width: Int,
    val height: Int,
    val url: String,
) {
    override fun toString() = "PreviewPhotoDto(redacted)"
}

@Serializable
internal data class DocumentPreviewDto(
    val kind: DocumentKind,
    val jobRevision: Int,
    val language: String,
    val content: ReceiptContentDto,
    val photos: List<PreviewPhotoDto> = emptyList(),
)

@Serializable
internal class PreviewRequest(
    val kind: String,
    val expectedRevision: Int,
    val language: String,
    val photoIds: List<String>,
)

/** The frozen receipt body. Field order and values never change between the first send and a retry. */
@Serializable
internal data class ReceiptRequest(
    val kind: String,
    val expectedRevision: Int,
    val requestKey: String,
    val language: String,
    val photoIds: List<String>,
)

@Serializable
internal class LinkRequest(
    val recipientEmail: String?,
    val expiresInDays: Int,
    val deleteAfterDeliveryDays: Int?,
    val saveEmailToCustomer: Boolean,
) {
    override fun toString() = "LinkRequest(redacted)"
}

/** Only the creation reply carries the URL. Keep it in memory for this screen and never persist or log it. */
@Serializable
internal data class CreatedLinkDto(
    val id: String,
    val documentId: String,
    val url: String,
    val recipientEmailMasked: String,
    val codeEmailStatus: CodeEmailStatus,
    @Serializable(with = InstantSerializer::class)
    val endsAt: Instant,
    val linkSentByWhatsApp: Boolean = false,
) {
    override fun toString() = "CreatedLinkDto(redacted)"
}

@Serializable
internal class SharedRequest(
    val channel: String,
)

@Serializable
internal class ResendResultDto(
    val linkId: String,
    val recipientEmailMasked: String,
    val codeEmailStatus: CodeEmailStatus,
) {
    override fun toString() = "ResendResultDto(redacted)"
}

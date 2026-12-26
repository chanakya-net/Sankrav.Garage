package com.sankrav.garage

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.documents.PdfStore
import com.sankrav.garage.core.documents.UriGrants
import com.sankrav.garage.features.documents.DocumentsHost
import com.sankrav.garage.features.documents.DocumentsModel
import java.io.File
import java.nio.file.Files

internal const val DOC_ID = "e0000000-0000-0000-0000-00000000000e"
internal const val LINK_ID = "f0000000-0000-0000-0000-00000000000f"
internal const val PHOTO_1 = "10000000-0000-0000-0000-000000000001"
internal const val PHOTO_2 = "20000000-0000-0000-0000-000000000002"

/** Grants are Android-only; JVM tests never hand a file to a viewer. */
internal class NoGrants : UriGrants {
    override fun grant(file: File) = throw UnsupportedOperationException()

    override fun revoke(uri: android.net.Uri) = Unit
}

internal fun pdfStore(maxBytes: Long = PdfStore.MAX_BYTES) = PdfStore(Files.createTempDirectory("pdfs").toFile(), NoGrants(), maxBytes)

internal fun journal() = OperationJournal(FakeOperationDao(), FakeDraftDao(), XorCipher(), FakeTransactor())

internal fun documentsModel(
    h: JobsHarness,
    journal: OperationJournal = journal(),
    store: PdfStore = pdfStore(),
    readinessInterval: Long = DocumentsModel.READINESS_INTERVAL_MS,
    now: () -> java.time.Instant = java.time.Instant::now,
) = DocumentsModel(GarageApi(h.server.url("/api/").toString(), "test"), h.session, journal, store, readinessInterval, now)

internal fun documentsHost(
    refreshes: MutableList<String> = mutableListOf(),
    lost: () -> Unit = {},
    applied: MutableList<JobDetailDto> = mutableListOf(),
) = DocumentsHost({ refreshes += "job" }, { applied += it }, lost, { refreshes += "customer" })

internal fun detail(
    revision: Int = 2,
    status: String = "Open",
) = garageJson.decodeFromString<JobDetailDto>(detailJson(revision, status = status))

internal fun documentsJson(versions: String = "") =
    """
    {"jobId":"$JOB_ID","defaultLanguage":"hi-IN",
    "linkDefaults":{"linkDefaultDays":7,"deleteAfterDeliveryDefault":false,"deleteAfterDeliveryDays":3},"versions":[$versions]}
    """.trimIndent()

internal fun versionJson(
    ready: Boolean = true,
    links: String = "",
    language: String = "hi-IN",
    photoCount: Int = 2,
) = """
    {"id":"$DOC_ID","jobId":"$JOB_ID","kind":"Intake","version":1,"language":"$language","photoCount":$photoCount,"pdfReady":$ready,
    "createdAt":"2026-12-16T04:30:00Z","createdByName":"Asha","links":[$links]}
    """.trimIndent()

internal fun linkJson(
    ends: String = "2099-01-01T00:00:00Z",
    revoked: String? = null,
    locked: Boolean = false,
    untilResend: Boolean = false,
): String {
    val revokedAt = if (revoked == null) "null" else "\"" + revoked + "\""
    return """
        {"id":"$LINK_ID","documentId":"$DOC_ID","recipientEmailMasked":"r***@example.test","codeEmailStatus":"Sent",
        "isLocked":$locked,"lockedUntilResend":$untilResend,"expiresAt":"2099-01-01T00:00:00Z","endsAt":"$ends",
        "revokedAt":$revokedAt,"createdAt":"2026-12-16T04:30:00Z","createdByName":"Asha"}
        """.trimIndent()
}

internal fun createdLinkJson(
    url: String = "https://share.test.invalid/d/abc",
    recipient: String = "r***@example.test",
    linkSentByWhatsApp: Boolean = false,
) = """
    {"id":"$LINK_ID","documentId":"$DOC_ID","url":"$url","recipientEmailMasked":"$recipient",
    "codeEmailStatus":"Queued","endsAt":"2099-01-01T00:00:00Z","linkSentByWhatsApp":$linkSentByWhatsApp}
    """.trimIndent()

internal fun savedPhotoJson(
    id: String,
    previewUrl: String = "https://test.invalid/b",
    expiresAt: String = "2099-12-17T00:10:00Z",
) = """
    {"id":"$id","jobId":"$JOB_ID","memberId":"$MEMBER_A","kind":"Outside","width":8,"height":6,"bytes":3,
    "takenAt":"2026-12-17T00:00:00Z","takenAtSource":"Device","locationSource":"None","uploadedAt":"2026-12-17T00:00:01Z",
    "phoneClockLooksWrong":false,"takenByName":"Asha","viewUrl":"https://test.invalid/a","previewUrl":"$previewUrl",
    "linksExpireAt":"$expiresAt"}
    """.trimIndent()

internal fun previewJson(vararg photos: String): String {
    val rows =
        photos.joinToString(",") { id ->
            """{"sourcePhotoId":"$id","kind":"Outside","takenAt":"2026-12-17T00:00:00Z","width":8,"height":6,""" +
                """"url":"https://test.invalid/p"}"""
        }
    return """
        {"kind":"Intake","jobRevision":2,"language":"hi-IN","content":{"workshop":{"name":"Garage","phone":"98","address":"Pune",
        "timeZone":"Asia/Kolkata"},"jobNumber":"J-0042","jobOpenedAt":"2026-12-10T04:30:00Z","customerName":"Ravi",
        "customerPhone":"98","vehicleRegistration":"MH12AB1234"},"photos":[$rows]}
        """.trimIndent()
}

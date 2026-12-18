package com.sankrav.garage.core.documents

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.Deadline
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_CREATED
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.JsonBody
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.api.jsonOf
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.db.Submission
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.core.photos.PhotoRepository
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.job
import kotlinx.coroutines.withContext
import java.io.File

/** Documents and links of one job in one workspace. Every write checks the reply belongs to the request. */
internal class DocumentRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val journal: OperationJournal,
    private val pdfs: PdfStore,
    val workspace: Workspace,
    val jobId: String,
) {
    private val photos = PhotoRepository(api, session)

    suspend fun load(): JobDocumentsDto =
        session.read(workspace.epoch) { token ->
            val documents = api.get<JobDocumentsDto>("jobs/$jobId/documents", token, deadline = Deadline.Document)
            if (documents.jobId != jobId || documents.versions.any { it.jobId != jobId || !it.id.matches(ID) }) throw ProtocolFailure()
            documents
        }

    /** Saved photos in gallery order. Local, unsent photos never appear here. */
    suspend fun savedPhotos(): List<JobPhotoDto> = photos.list(workspace, jobId)

    suspend fun preview(
        revision: Int,
        language: String,
        photoIds: List<String>,
    ): DocumentPreviewDto =
        session.read(workspace.epoch) { token ->
            val body = jsonOf(PreviewRequest(DocumentKind.Intake.name, revision, language, photoIds))
            val preview = api.send<DocumentPreviewDto>(Verb.Post, "jobs/$jobId/documents/preview", token, body, Deadline.Document).value
            val returned = preview.photos.map { it.sourcePhotoId.lowercase() }.toSet()
            if (preview.kind != DocumentKind.Intake || returned != photoIds.map { it.lowercase() }.toSet()) throw ProtocolFailure()
            preview
        }

    suspend fun pending(): List<PendingOperation> = withContext(Dispatchers.IO) { journal.pendingReceipts(workspace.scope, jobId) }

    suspend fun forget(id: String) = journal.discard(workspace.scope, id)

    /** Freezes [request] before the first send. A retry resends the identical body under the same key. */
    suspend fun saveReceipt(
        request: ReceiptRequest,
        retry: Boolean,
    ): Submission<DocumentVersionDto> =
        withContext(Dispatchers.IO) {
            val body = garageJson.encodeToString(ReceiptRequest.serializer(), request)
            val accept: (DocumentVersionDto) -> Boolean = { matches(it, request) }
            if (retry) {
                journal.retry(workspace.scope, request.requestKey, ::sendReceipt, accept) ?: throw ProtocolFailure()
            } else {
                val operation = NewOperation(request.requestKey, CommandType.IntakeReceipt, jobId, body)
                journal.submit(workspace.scope, operation, ::sendReceipt, accept)
            }
        }

    /** The frozen request of a pending record, for an explicit retry with its original key and body. */
    fun frozen(pending: PendingOperation): ReceiptRequest = api.decode(pending.body)

    private suspend fun sendReceipt(body: String): DocumentVersionDto =
        session.write(workspace.epoch) { token ->
            val reply = api.exchange(ApiCall(Verb.Post, "jobs/$jobId/documents", token, JsonBody(body), deadline = Deadline.Document))
            if (reply.status != HTTP_CREATED && reply.status != HTTP_OK) throw ProtocolFailure()
            api.decode<DocumentVersionDto>(reply.body)
        }

    private fun matches(
        version: DocumentVersionDto,
        request: ReceiptRequest,
    ) = version.jobId == jobId && version.kind == DocumentKind.Intake && version.version >= 1 &&
        version.language.equals(request.language, ignoreCase = true) && version.photoCount == request.photoIds.size

    /** Streams the PDF into its private folder, refusing one over the size limit. Document.PdfNotReady leaves nothing behind. */
    suspend fun pdf(
        version: DocumentVersionDto,
        jobNumber: String,
    ): File {
        val name = DocumentRules.fileName(version.kind, jobNumber, version.version)
        return session.read(workspace.epoch) { token ->
            val call = ApiCall(Verb.Get, "documents/${version.id}/pdf", token, deadline = Deadline.Document)
            val job = currentCoroutineContext().job
            api.stream(call, PdfActions.PDF, pdfs.maxBytes) { input -> pdfs.save(version.id, name, input) { job.isActive } }
        }
    }

    suspend fun createLink(
        documentId: String,
        request: LinkRequest,
    ): CreatedLinkDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<CreatedLinkDto>(Verb.Post, "documents/$documentId/links", token, jsonOf(request), Deadline.Document)
            val link = sent.value
            if (sent.status != HTTP_CREATED || link.documentId != documentId || !link.id.matches(ID) || !link.url.matches(URL)) {
                throw ProtocolFailure()
            }
            link
        }

    suspend fun shared(
        linkId: String,
        channel: String,
    ) = session.write(workspace.epoch) { token ->
        api.sendNoContent(Verb.Post, "document-links/$linkId/shared", token, jsonOf(SharedRequest(channel)), Deadline.Document)
    }

    suspend fun resend(linkId: String): ResendResultDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<ResendResultDto>(Verb.Post, "document-links/$linkId/resend-code", token, null, Deadline.Document)
            if (sent.status != HTTP_OK || sent.value.linkId != linkId) throw ProtocolFailure()
            sent.value
        }

    suspend fun revoke(linkId: String) =
        session.write(workspace.epoch) { token ->
            api.sendNoContent(Verb.Delete, "document-links/$linkId", token, null, Deadline.Document)
        }

    fun share(file: File) = pdfs.share(file)

    private companion object {
        val ID = Regex("[0-9a-fA-F-]{36}")
        val URL = Regex("https?://\\S+")
    }
}

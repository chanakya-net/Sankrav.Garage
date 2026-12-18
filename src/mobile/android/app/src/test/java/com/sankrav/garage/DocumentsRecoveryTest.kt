package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.documents.PdfStore
import com.sankrav.garage.features.documents.DocumentSheet
import com.sankrav.garage.features.documents.DocumentsModel
import kotlinx.coroutines.cancel
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.file.Files
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger

/** Conflicts, revision changes and PDF readiness on the Documents tab. */
internal class DocumentsRecoveryTest {
    private val refreshes = CopyOnWriteArrayList<String>()
    private val applied = CopyOnWriteArrayList<JobDetailDto>()

    private fun JobsHarness.bound(
        docs: DocumentsModel,
        revision: Int = 2,
    ) {
        act { docs.bind(workspace, detail(revision), documentsHost(refreshes, applied = applied)) }
        waitFor { !docs.state.busy && docs.state.documents != null }
    }

    private fun JobsHarness.done(docs: DocumentsModel) =
        act {
            docs.reset()
            docs.viewModelScope.cancel()
        }

    private fun JobsHarness.reads() = requests("/api/jobs/$JOB_ID/documents").count { it.method == "GET" }

    private fun harness(
        documents: () -> String = { documentsJson() },
        other: (RecordedRequest) -> MockResponse? = { null },
    ) = JobsHarness { request ->
        when (route(request)) {
            "GET /api/jobs/$JOB_ID/documents" -> json(200, documents())
            "GET /api/jobs/$JOB_ID/photos" -> json(200, "[" + savedPhotoJson(PHOTO_1) + "]")
            else -> other(request)
        }
    }

    @Test
    fun previewConflictTakesTheServersJobSoTheNextPreviewUsesItsRevision() {
        val conflict = """{"code":"Job.RevisionConflict","current":""" + detailJson(5) + "}"
        harness { request ->
            if (route(request) == "POST /api/jobs/$JOB_ID/documents/preview") json(409, conflict) else null
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.preview() }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertEquals(5, applied.single().revision)
            assertNull(docs.state.sheet)
            h.done(docs)
        }
    }

    @Test
    fun previewConflictWithoutTheCurrentJobReadsTheJobAgain() {
        harness { request ->
            if (route(request) == "POST /api/jobs/$JOB_ID/documents/preview") json(409, """{"code":"Job.RevisionConflict"}""") else null
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.preview() }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertEquals(listOf("job"), refreshes.toList())
            assertTrue(applied.isEmpty())
            h.done(docs)
        }
    }

    @Test
    fun aNewerJobRevisionReadsTheDocumentsAgainWithoutReloadingOnTheSameRevision() {
        harness().use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            assertEquals(1, h.reads())
            h.act { docs.bind(h.workspace, detail(2), documentsHost(refreshes)) }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.reads())
            h.act { docs.bind(h.workspace, detail(3), documentsHost(refreshes)) }
            h.waitFor { h.reads() == 2 && !docs.state.busy }
            h.done(docs)
        }
    }

    @Test
    fun completedWorkRefusesReceiptsButACancelledJobDoesNot() {
        harness().use { h ->
            val docs = documentsModel(h)
            h.act { docs.bind(h.workspace, detail(status = "WorkComplete"), documentsHost(refreshes)) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            assertEquals(false, docs.canCreate)
            assertEquals(0, h.requests("/api/jobs/$JOB_ID/photos").size)
            h.act { docs.bind(h.workspace, detail(revision = 3, status = "Cancelled"), documentsHost(refreshes)) }
            assertEquals(true, docs.canCreate)
            h.done(docs)
        }
    }

    @Test
    fun aRenderingPdfIsCheckedUntilReady() {
        val reads = AtomicInteger()
        harness(documents = { documentsJson(versionJson(ready = reads.incrementAndGet() > 2)) }).use { h ->
            val docs = documentsModel(h, readinessInterval = FAST_MS)
            h.bound(docs)
            h.waitFor {
                docs.state.documents
                    ?.versions
                    ?.single()
                    ?.pdfReady == true
            }
            Thread.sleep(SETTLE_MS)
            assertEquals(3, h.reads())
            assertEquals(1, h.requests("/api/jobs/$JOB_ID/photos").size)
            h.done(docs)
        }
    }

    @Test
    fun aPdfNotReadyDownloadClearsItsSpinnerEvenWhenTheListSaidReady() {
        harness(documents = { documentsJson(versionJson()) }) { request ->
            if (route(request) == "GET /api/documents/$DOC_ID/pdf") json(503, """{"code":"Document.PdfNotReady"}""") else null
        }.use { h ->
            val docs = documentsModel(h, readinessInterval = FAST_MS)
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.openPdf(version, print = false) }
            h.waitFor { !docs.state.busy && version.id in docs.state.preparing }
            h.waitFor { docs.state.preparing.isEmpty() }
            assertTrue(h.reads() >= 2)
            h.done(docs)
        }
    }

    @Test
    fun leavingTheTabStopsReadinessChecksAndReturningResumesThem() {
        harness(documents = { documentsJson(versionJson(ready = false)) }).use { h ->
            val docs = documentsModel(h, readinessInterval = FAST_MS)
            h.bound(docs)
            h.act { docs.stopChecks() }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.reads())
            h.act { docs.returned() }
            h.waitFor { h.reads() > 1 }
            h.done(docs)
        }
    }

    @Test
    fun aPdfDeclaredLargerThanTheLimitIsRefusedBeforeItIsSaved() {
        harness(documents = { documentsJson(versionJson()) }) { request ->
            if (route(request) == "GET /api/documents/$DOC_ID/pdf") {
                MockResponse
                    .Builder()
                    .code(200)
                    .addHeader("Content-Type", "application/pdf")
                    .body("%PDF-1.7 far too long")
                    .build()
            } else {
                null
            }
        }.use { h ->
            val docs = documentsModel(h, store = pdfStore(maxBytes = 8))
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.openPdf(version, print = false) }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertNull(docs.state.handoff)
            h.done(docs)
        }
    }

    @Test
    fun anUncertainLinkCreationWithRetryAfterWaitsBeforeReadingTheList() {
        harness(documents = { documentsJson(versionJson()) }) { request ->
            if (route(request) == "POST /api/documents/$DOC_ID/links") {
                MockResponse
                    .Builder()
                    .code(503)
                    .addHeader("Content-Type", "application/json")
                    .addHeader("Retry-After", "30")
                    .body("""{"code":"Server.Unavailable"}""")
                    .build()
            } else {
                null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.links.open(checkNotNull(docs.state.documents).versions.single()) }
            val draft = (docs.state.sheet as DocumentSheet.Share).draft
            h.act {
                docs.links.edit(draft.copy(email = "ravi@example.test"))
                docs.links.create()
            }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertEquals(R.string.documents_link_unconfirmed, docs.state.error)
            assertTrue(docs.state.reconcileLinks)
            assertTrue(docs.state.retryAt != null)
            assertEquals(1, h.reads())
            h.done(docs)
        }
    }

    @Test
    fun aReceiptRefusedBecauseTheJobIsGoneLeavesTheJob() {
        var gone = false
        harness { request ->
            when (route(request)) {
                "POST /api/jobs/$JOB_ID/documents/preview" -> json(200, previewJson(PHOTO_1))
                "POST /api/jobs/$JOB_ID/documents" -> json(404, """{"code":"Job.NotFound"}""")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act { docs.bind(h.workspace, detail(), documentsHost(refreshes, lost = { gone = true })) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            h.act { docs.preview() }
            h.waitFor { docs.state.sheet is DocumentSheet.Preview }
            h.act { docs.saveReceipt() }
            h.waitFor { gone }
            assertNull(docs.state.documents)
            h.done(docs)
        }
    }

    @Test
    fun aSavedCustomerEmailReachesTheShareFormWithoutANewRevision() {
        harness(documents = { documentsJson(versionJson()) }).use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.bind(h.workspace, detail().copy(customerEmail = "ravi@example.test"), documentsHost(refreshes)) }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, h.reads())
            h.act { docs.links.open(checkNotNull(docs.state.documents).versions.single()) }
            assertEquals("ravi@example.test", (docs.state.sheet as DocumentSheet.Share).draft.savedEmail)
            h.done(docs)
        }
    }

    @Test
    fun aPdfThatCannotBeWrittenSaysTheStorageFailedRatherThanAServerError() {
        val blocked = Files.createTempFile("pdfs", ".blocked").toFile()
        harness(documents = { documentsJson(versionJson()) }) { request ->
            if (route(request) == "GET /api/documents/$DOC_ID/pdf") {
                MockResponse
                    .Builder()
                    .code(200)
                    .addHeader("Content-Type", "application/pdf")
                    .body("%PDF-1.7")
                    .build()
            } else {
                null
            }
        }.use { h ->
            val docs = documentsModel(h, store = PdfStore(blocked, NoGrants()))
            h.bound(docs)
            h.act { docs.openPdf(checkNotNull(docs.state.documents).versions.single(), print = false) }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertEquals(R.string.documents_storage_failed, docs.state.error)
            h.done(docs)
        }
    }

    @Test
    fun aNewJobAfterLeavingTheTabStillChecksReadiness() {
        harness(documents = { documentsJson(versionJson(ready = false)) }).use { h ->
            val docs = documentsModel(h, readinessInterval = FAST_MS)
            h.bound(docs)
            h.act {
                docs.stopChecks()
                docs.reset()
            }
            h.bound(docs)
            h.waitFor { h.reads() > 2 }
            h.done(docs)
        }
    }

    @Test
    fun aRefusedShareRecordWaitsOutRetryAfterAndReplacesTheNotice() {
        harness(documents = { documentsJson(versionJson()) }) { request ->
            when (route(request)) {
                "POST /api/documents/$DOC_ID/links" -> {
                    json(201, createdLinkJson())
                }

                "POST /api/document-links/$LINK_ID/shared" -> {
                    MockResponse
                        .Builder()
                        .code(429)
                        .addHeader("Content-Type", "application/json")
                        .addHeader("Retry-After", "30")
                        .body("""{"code":"RateLimit.Exceeded"}""")
                        .build()
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.links.open(checkNotNull(docs.state.documents).versions.single()) }
            val draft = (docs.state.sheet as DocumentSheet.Share).draft
            h.act {
                docs.links.edit(draft.copy(email = "ravi@example.test"))
                docs.links.create()
            }
            h.waitFor { docs.state.sheet is DocumentSheet.Created && !docs.state.busy }
            h.act {
                docs.links.copied(true)
                assertEquals(R.string.documents_link_copied, docs.state.notice)
            }
            h.waitFor { docs.state.error != null && docs.state.retryAt != null }
            assertNull(docs.state.notice)
            assertTrue(docs.state.retryAt != null)
            h.done(docs)
        }
    }

    private companion object {
        const val FAST_MS = 40L
        const val SETTLE_MS = 300L
    }
}

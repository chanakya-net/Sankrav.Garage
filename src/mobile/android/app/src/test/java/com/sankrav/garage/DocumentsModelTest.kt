package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.documents.ShareSelections
import com.sankrav.garage.features.documents.DocumentSheet
import com.sankrav.garage.features.documents.DocumentsModel
import kotlinx.coroutines.cancel
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

internal class DocumentsModelTest {
    private fun JobsHarness.bound(docs: DocumentsModel) {
        act { docs.bind(workspace, detail(), documentsHost()) }
        waitFor { !docs.state.busy && docs.state.documents != null }
    }

    private fun JobsHarness.done(docs: DocumentsModel) =
        act {
            docs.reset()
            docs.viewModelScope.cancel()
        }

    private fun JobsHarness.bodies(path: String) = requests(path).filter { it.method == "POST" }.map { checkNotNull(it.body).utf8() }

    @Test
    fun intakeShareWaitsForUploadsAndOffersTheNewVersionWithoutSendingAnEmail() {
        val reads = AtomicInteger()
        val before = "[" + savedPhotoJson(PHOTO_2) + "]"
        val after = "[" + savedPhotoJson(PHOTO_1) + "," + savedPhotoJson(PHOTO_2) + "]"
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson(""))
                "GET /api/jobs/$JOB_ID/photos" -> json(200, if (reads.getAndIncrement() == 0) before else after)
                "POST /api/jobs/$JOB_ID/documents" -> json(201, versionJson(language = "kn-IN", photoCount = 1))
                "POST /api/documents/$DOC_ID/links" -> json(400, """{"code":"DocumentLink.EmailRequired"}""")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act { docs.bind(h.workspace, detail().copy(customerEmail = null), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            h.act {
                docs.uploads(1)
                docs.setLanguage("kn-IN")
                docs.togglePhoto(PHOTO_2)
                docs.shareReceipt()
            }
            assertTrue(h.bodies("/api/jobs/$JOB_ID/documents").isEmpty())
            h.act { docs.uploads(0) }
            h.waitFor { !docs.state.busy && docs.state.receipt != null }
            assertEquals("kn-IN", docs.state.receipt?.language)
            assertEquals(listOf(PHOTO_1), docs.state.receipt?.selected)
            h.act { docs.shareReceipt() }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Share }
            assertTrue(h.bodies("/api/jobs/$JOB_ID/documents").single().contains(PHOTO_1))
            assertNull(docs.links.shareToken())
            h.done(docs)
        }
    }

    @Test
    fun rejectedLinkLeavesTheSavedReceiptAvailableWithoutAnotherVersion() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson())
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[" + savedPhotoJson(PHOTO_1) + "," + savedPhotoJson(PHOTO_2) + "]")
                "POST /api/jobs/$JOB_ID/documents" -> json(201, versionJson())
                "POST /api/documents/$DOC_ID/links" -> json(400, """{"code":"Document.InvalidEmail"}""")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            val job = detail().copy(customerEmail = "ravi@example.test")
            h.act { docs.bind(h.workspace, job, documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            h.act { docs.shareReceipt() }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            val version = requireNotNull(docs.state.documents).versions.single()
            assertEquals(DOC_ID, version.id)
            h.act {
                docs.shareReceipt()
                assertTrue(!docs.state.busy)
                docs.links.open(version)
            }
            assertTrue(docs.state.sheet is DocumentSheet.Share)
            assertEquals(1, h.bodies("/api/jobs/$JOB_ID/documents").size)
            h.done(docs)
        }
    }

    @Test
    fun intakeShareUsesSavedEmailAndLaunchesTheChooserOnce() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson())
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[" + savedPhotoJson(PHOTO_1) + "," + savedPhotoJson(PHOTO_2) + "]")
                "POST /api/jobs/$JOB_ID/documents" -> json(201, versionJson())
                "POST /api/documents/$DOC_ID/links" -> json(201, createdLinkJson())
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act { docs.bind(h.workspace, detail().copy(customerEmail = "ravi@example.test"), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            h.act { docs.shareReceipt() }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            assertTrue(h.bodies("/api/documents/$DOC_ID/links").single().contains("ravi@example.test"))
            h.act {
                val token = requireNotNull(docs.links.shareToken())
                assertTrue(docs.links.takeChooser(token))
                assertTrue(!docs.links.takeChooser(token))
            }
            h.done(docs)
        }
    }

    @Test
    fun intakeShareSentByWhatsAppSkipsPhoneChooser() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson())
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[]")
                "POST /api/jobs/$JOB_ID/documents" -> json(201, versionJson(photoCount = 0))
                "POST /api/documents/$DOC_ID/links" -> json(201, createdLinkJson(recipient = "+91 ****12", linkSentByWhatsApp = true))
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act { docs.bind(h.workspace, detail().copy(customerEmail = null), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            h.act { docs.shareReceipt() }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            h.act {
                val token = requireNotNull(docs.links.shareToken())
                assertTrue(!docs.links.takeChooser(token))
            }
            h.done(docs)
        }
    }

    @Test
    fun lostReceiptReplyKeepsTheKeyAndPhotoOrderForAnExplicitRetry() {
        val sends = AtomicInteger()
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(if (sends.get() > 1) versionJson() else ""))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    json(200, "[" + savedPhotoJson(PHOTO_1) + "," + savedPhotoJson(PHOTO_2) + "]")
                }

                "POST /api/jobs/$JOB_ID/documents/preview" -> {
                    json(200, previewJson(PHOTO_2, PHOTO_1))
                }

                "POST /api/jobs/$JOB_ID/documents" -> {
                    if (sends.incrementAndGet() == 1) json(500, """{"code":"Server.Error"}""") else json(201, versionJson())
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            assertEquals("hi-IN", docs.state.receipt?.language)
            h.act {
                docs.togglePhoto(PHOTO_1)
                docs.togglePhoto(PHOTO_1)
            }
            assertEquals(listOf(PHOTO_2, PHOTO_1), docs.state.receipt?.selected)
            h.act { docs.preview() }
            h.waitFor { docs.state.sheet is DocumentSheet.Preview }
            h.act { docs.saveReceipt() }
            h.waitFor { !docs.state.busy && docs.state.pending.isNotEmpty() }
            assertEquals(R.string.documents_receipt_unconfirmed, docs.state.error)
            assertNull(docs.state.sheet)
            h.waitFor { docs.state.retryAt == null }
            h.act {
                docs.retry(
                    docs.state.pending
                        .single()
                        .id,
                )
            }
            h.waitFor { !docs.state.busy && docs.state.pending.isEmpty() }
            val sent = h.bodies("/api/jobs/$JOB_ID/documents")
            assertEquals(2, sent.size)
            assertEquals(sent[0], sent[1])
            assertTrue(sent[0].indexOf(PHOTO_2) < sent[0].indexOf(PHOTO_1))
            assertEquals(R.string.documents_version_saved, docs.state.notice)
            h.done(docs)
        }
    }

    @Test
    fun rateLimitedFirstSendLeavesNoPendingReceipt() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson())
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[" + savedPhotoJson(PHOTO_1) + "]")
                "POST /api/jobs/$JOB_ID/documents/preview" -> json(200, previewJson(PHOTO_1))
                "POST /api/jobs/$JOB_ID/documents" -> json(503, """{"code":"RateLimit.Unavailable"}""")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act { docs.preview() }
            h.waitFor { docs.state.sheet is DocumentSheet.Preview }
            h.act { docs.saveReceipt() }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertTrue(docs.state.pending.isEmpty())
            h.done(docs)
        }
    }

    @Test
    fun dismissedChooserRecordsNothingAndEachChannelIsRecordedOnce() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson(versionJson()))
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[]")
                "POST /api/documents/$DOC_ID/links" -> json(201, createdLinkJson())
                "POST /api/document-links/$LINK_ID/shared" -> empty(204)
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.links.open(version) }
            val draft = (docs.state.sheet as DocumentSheet.Share).draft
            assertEquals("7", draft.days)
            h.act {
                docs.links.edit(draft.copy(email = "ravi@example.test"))
                docs.links.create()
            }
            h.waitFor { docs.state.sheet is DocumentSheet.Created }
            val shared = "/api/document-links/$LINK_ID/shared"
            ShareSelections.emit("not-this-link")
            Thread.sleep(SETTLE_MS)
            assertEquals(0, h.requests(shared).size)
            val token = checkNotNull(docs.links.shareToken())
            ShareSelections.emit(token)
            ShareSelections.emit(token)
            h.waitFor { h.requests(shared).size == 1 }
            h.act {
                docs.links.copied(true)
                docs.links.copied(true)
            }
            h.waitFor { h.requests(shared).size == 2 }
            Thread.sleep(SETTLE_MS)
            assertEquals(listOf("share", "copy"), h.bodies(shared).map { it.substringAfter(":\"").substringBefore("\"") })
            h.done(docs)
        }
    }

    @Test
    fun uncertainLinkCreationReconcilesWithoutSendingAgain() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson(versionJson()))
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[]")
                "POST /api/documents/$DOC_ID/links" -> json(502, """{"code":"RateLimit.Unavailable"}""")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.links.open(version) }
            val draft = (docs.state.sheet as DocumentSheet.Share).draft
            h.act {
                docs.links.edit(draft.copy(email = "ravi@example.test"))
                docs.links.create()
            }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertEquals(R.string.documents_link_unconfirmed, docs.state.error)
            assertNull(docs.state.sheet)
            assertEquals(1, h.requests("/api/documents/$DOC_ID/links").size)
            assertEquals(2, h.requests("/api/jobs/$JOB_ID/documents").size)
            h.done(docs)
        }
    }

    @Test
    fun pendingPdfIsWatchedAndNeverDownloaded() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson(versionJson(ready = false)))
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[]")
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.openPdf(version, print = false) }
            assertTrue(version.id in docs.state.preparing)
            assertEquals(R.string.documents_pdf_preparing, docs.state.notice)
            assertEquals(0, h.requests("/api/documents/$DOC_ID/pdf").size)
            assertNull(docs.state.handoff)
            h.done(docs)
        }
    }

    @Test
    fun readyPdfIsStreamedToAPrivateFileAndAWrongTypeIsRefused() {
        var type = "application/pdf"
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versionJson()))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    json(200, "[]")
                }

                "GET /api/documents/$DOC_ID/pdf" -> {
                    MockResponse
                        .Builder()
                        .code(200)
                        .addHeader("Content-Type", type)
                        .body("%PDF-1.7 test")
                        .build()
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            val version = checkNotNull(docs.state.documents).versions.single()
            h.act { docs.openPdf(version, print = true) }
            h.waitFor { docs.state.handoff != null }
            val handoff = checkNotNull(docs.state.handoff)
            assertEquals("intake-receipt-J-0042-v1.pdf", handoff.title)
            assertTrue(handoff.print)
            assertEquals("%PDF-1.7 test", handoff.file.readText())
            h.act { docs.handedOff(handoff.id, launched = true) }
            assertNull(docs.state.handoff)
            type = "text/html"
            h.act { docs.openPdf(version, print = false) }
            h.waitFor { !docs.state.busy && docs.state.error != null }
            assertNull(docs.state.handoff)
            h.done(docs)
        }
    }

    @Test
    fun workshopMechanicCannotCreateReceiptsOrLinks() {
        JobsHarness(role = "Mechanic") { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson(versionJson()))
                else -> null
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.bound(docs)
            h.act {
                docs.preview()
                docs.links.open(checkNotNull(docs.state.documents).versions.single())
            }
            assertNull(docs.state.sheet)
            assertEquals(0, h.requests("/api/jobs/$JOB_ID/photos").size)
            h.done(docs)
        }
    }

    private companion object {
        const val SETTLE_MS = 150L
    }
}

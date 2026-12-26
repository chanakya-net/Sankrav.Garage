package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.features.documents.DocumentSheet
import com.sankrav.garage.features.documents.DocumentsModel
import kotlinx.coroutines.cancel
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

internal class DocumentsAutoAndRenewalTest {
    private val baseTime = Instant.parse("2026-12-26T18:00:00Z")
    private val validUrl = "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/devstoreaccount1/p1.jpg?sig=v1"
    private val renewedUrl = "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/devstoreaccount1/p1.jpg?sig=v2"

    private fun JobsHarness.done(docs: DocumentsModel) =
        act {
            docs.reset()
            docs.viewModelScope.cancel()
        }

    private fun JobsHarness.posts(path: String) = requests(path).filter { it.method == "POST" }

    private fun JobsHarness.bodies(path: String) = posts(path).map { checkNotNull(it.body).utf8() }

    @Test
    fun renewalOnlySwapsExistingUrlsSoNewUploadsAreStillAutoSelected() {
        var now = baseTime
        var photoCalls = 0
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    photoCalls++
                    if (photoCalls == 1) {
                        json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                    } else {
                        val p1 = savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")
                        val p2 = savedPhotoJson(PHOTO_2, validUrl, "2026-12-26T18:10:00Z")
                        json(200, "[$p1,$p2]")
                    }
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h, now = { now })
            h.act {
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(1)
            }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 1 }
            // Renewal sees PHOTO_2 on the server, but must NOT insert it ahead of fetch().
            assertTrue(docs.photos.renew())
            h.waitFor {
                docs.state.photos
                    .first()
                    .previewUrl == renewedUrl
            }
            assertEquals(listOf(PHOTO_1), docs.state.photos.map { it.id })
            // Now upload settles: fetch() sees PHOTO_2 as newly added and auto-selects it.
            h.act { docs.uploads(0) }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 2 }
            assertEquals(listOf(PHOTO_1, PHOTO_2), docs.state.receipt?.selected)
            h.done(docs)
        }
    }

    @Test
    fun renewalIgnoresNonExpiredErrorsDoesNotLoopAndHonoursRetryAfter() {
        var now = baseTime
        var mode = "fresh"
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    when (mode) {
                        "fresh" -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:10:00Z")}]")
                        }

                        "expired" -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                        }

                        "429" -> {
                            MockResponse
                                .Builder()
                                .code(429)
                                .addHeader("Retry-After", "60")
                                .body("{}")
                                .build()
                        }

                        else -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")}]")
                        }
                    }
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h, now = { now })
            h.act { docs.bind(h.workspace, detail(), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 1 }
            val resolved = checkNotNull(imageUrl(validUrl))
            // Non-expired link failure must NOT auto-renew.
            assertFalse(docs.photos.renew(resolved))
            assertEquals(1, h.requests("/api/jobs/$JOB_ID/photos").size)

            // Reload with an expiring link; first error renews once, second error on same URL does not loop.
            mode = "expired"
            h.act { docs.reload() }
            h.waitFor { !docs.state.busy && h.requests("/api/jobs/$JOB_ID/photos").size == 2 }
            mode = "429"
            assertTrue(docs.photos.renew(resolved))
            h.waitFor { docs.state.retryAt != null }
            now = now.plusSeconds(15)
            assertFalse(docs.photos.renew(resolved))
            h.done(docs)
        }
    }

    @Test
    fun stopCancelsInFlightRenewalAndClearsThrottle() {
        val now = baseTime
        val renewalEntered = CountDownLatch(1)
        val releaseRenewal = CountDownLatch(1)
        var calls = 0
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    calls++
                    when (calls) {
                        1 -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                        }

                        2 -> {
                            renewalEntered.countDown()
                            releaseRenewal.await(3, TimeUnit.SECONDS)
                            json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                        }

                        else -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")}]")
                        }
                    }
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h, now = { now })
            h.act { docs.bind(h.workspace, detail(), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 1 }
            assertTrue(docs.photos.renew())
            assertTrue(renewalEntered.await(3, TimeUnit.SECONDS))
            // Cancelling via stopChecks clears the throttle so immediate renewal can run.
            h.act { docs.stopChecks() }
            releaseRenewal.countDown()
            assertTrue(docs.photos.renew())
            h.waitFor {
                docs.state.photos
                    .first()
                    .previewUrl == renewedUrl
            }
            h.done(docs)
        }
    }

    @Test
    fun autoSendsFirstIntakeReceiptOnceWithoutShareChooserAfterUploadsSettle() {
        var versions = ""
        var photoCalls = 0
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versions))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    photoCalls++
                    if (photoCalls == 1) json(200, "[]") else json(200, "[${savedPhotoJson(PHOTO_1)}]")
                }

                "POST /api/jobs/$JOB_ID/documents" -> {
                    versions = versionJson(photoCount = 1)
                    json(201, versions)
                }

                "POST /api/documents/$DOC_ID/links" -> {
                    json(201, createdLinkJson(recipient = "+91 •••••• 0000", linkSentByWhatsApp = true))
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act {
                docs.expectIntake(JOB_ID)
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(null)
            }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.act { docs.uploads(1) }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.act { docs.uploads(0) }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            val created = (docs.state.sheet as DocumentSheet.Created).created
            assertFalse(created.launchChooser)
            assertTrue(created.link.linkSentByWhatsApp)
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            assertTrue(h.bodies("/api/jobs/$JOB_ID/documents").single().contains(PHOTO_1))
            h.done(docs)
        }
    }

    @Test
    fun openingExistingJobOrPendingReceiptOrLeavingTabNeverAutoSends() {
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> json(200, documentsJson())
                "GET /api/jobs/$JOB_ID/photos" -> json(200, "[]")
                "POST /api/jobs/$JOB_ID/documents" -> json(502, """{"code":"RateLimit.Unavailable"}""")
                else -> null
            }
        }.use { h ->
            val existing = documentsModel(h)
            h.act {
                existing.bind(h.workspace, detail(), documentsHost())
                existing.uploads(0)
            }
            h.waitFor { !existing.state.busy && existing.state.documents != null }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(existing)

            val leaving = documentsModel(h)
            h.act {
                leaving.expectIntake(JOB_ID)
                leaving.bind(h.workspace, detail(), documentsHost())
                leaving.uploads(1)
            }
            h.waitFor { !leaving.state.busy && leaving.state.documents != null }
            h.act {
                leaving.cancelAutoSend()
                leaving.uploads(0)
            }
            h.waitFor { !leaving.state.busy }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(leaving)

            // Record an uncertain pending receipt in the shared journal, then reopen with expectIntake.
            val sharedJournal = journal()
            val uncertain = documentsModel(h, sharedJournal)
            h.act {
                uncertain.expectIntake(JOB_ID)
                uncertain.bind(h.workspace, detail(), documentsHost())
                uncertain.uploads(0)
            }
            h.waitFor { !uncertain.state.busy && uncertain.state.pending.isNotEmpty() }
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(uncertain)

            val reopened = documentsModel(h, sharedJournal)
            h.act {
                reopened.expectIntake(JOB_ID)
                reopened.bind(h.workspace, detail(), documentsHost())
                reopened.uploads(0)
            }
            h.waitFor { !reopened.state.busy && reopened.state.documents != null }
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(reopened)
        }
    }

    @Test
    fun autoSendOpensShareSheetOnEmailRequiredAndTriesOnlyOnceAfterFailure() {
        var mode = "emailRequired"
        var versions = ""
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versions))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    json(200, "[]")
                }

                "POST /api/jobs/$JOB_ID/documents" -> {
                    if (mode == "fail") {
                        json(500, """{"code":"Server.Error"}""")
                    } else {
                        versions = versionJson(photoCount = 0)
                        json(201, versions)
                    }
                }

                "POST /api/documents/$DOC_ID/links" -> {
                    json(400, """{"code":"DocumentLink.EmailRequired"}""")
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act {
                docs.expectIntake(JOB_ID)
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(0)
            }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Share }
            assertNull(docs.state.error)
            h.done(docs)

            versions = ""
            mode = "fail"
            val failing = documentsModel(h)
            h.act {
                failing.expectIntake(JOB_ID)
                failing.bind(h.workspace, detail(), documentsHost())
                failing.uploads(0)
            }
            h.waitFor { !failing.state.busy && failing.state.error != null }
            assertNotNull(failing.state.error)
            val before = h.posts("/api/jobs/$JOB_ID/documents").size
            h.act { failing.uploads(0) }
            assertEquals(before, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(failing)
        }
    }

    @Test
    fun autoSendOpensShareSheetWhenEmailChangesMidSave() {
        val saving = CountDownLatch(1)
        val resumeSave = CountDownLatch(1)
        var versions = ""
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versions))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    json(200, "[]")
                }

                "POST /api/jobs/$JOB_ID/documents" -> {
                    saving.countDown()
                    resumeSave.await(3, TimeUnit.SECONDS)
                    versions = versionJson(photoCount = 0)
                    json(201, versions)
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h)
            h.act {
                docs.expectIntake(JOB_ID)
                docs.bind(h.workspace, detail().copy(customerEmail = "   "), documentsHost())
                docs.uploads(0)
            }
            assertTrue(saving.await(3, TimeUnit.SECONDS))
            // Customer email edited while receipt save is in flight.
            h.act { docs.bind(h.workspace, detail().copy(customerEmail = "new@example.test"), documentsHost()) }
            resumeSave.countDown()
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Share }
            assertEquals(0, h.posts("/api/documents/$DOC_ID/links").size)
            h.done(docs)
        }
    }
}

package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.features.documents.DocumentSheet
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsModel
import kotlinx.coroutines.cancel
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

internal class DocumentsAutoLifecycleTest {
    private val baseTime = Instant.parse("2026-12-26T18:00:00Z")
    private val validUrl = "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/devstoreaccount1/p1.jpg?sig=v1"
    private val renewedUrl = "http://localhost:${BuildConfig.EMULATOR_PHOTO_PORT}/devstoreaccount1/p1.jpg?sig=v2"

    private fun JobsHarness.done(
        docs: DocumentsModel,
        jobs: JobsModel? = null,
    ) = act {
        docs.reset()
        docs.viewModelScope.cancel()
        jobs?.reset()
        jobs?.viewModelScope?.cancel()
    }

    private fun JobsHarness.posts(path: String) = requests(path).filter { it.method == "POST" }

    private fun JobsHarness.bodies(path: String) = posts(path).map { checkNotNull(it.body).utf8() }

    @Test
    fun openCreatedJobWithRealJobsModelWiredToDocumentsResetAutoSendsOnce() {
        var versions = ""
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs" -> {
                    json(200, """{"items":[],"nextCursor":null}""")
                }

                "GET /api/jobs/$JOB_ID", "GET /api/jobs/$OTHER_JOB" -> {
                    json(200, detailJson(revision = 2))
                }

                "GET /api/jobs/$JOB_ID/history", "GET /api/jobs/$OTHER_JOB/history" -> {
                    json(200, "[]")
                }

                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versions))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    json(200, "[]")
                }

                "POST /api/jobs/$JOB_ID/documents" -> {
                    versions = versionJson(photoCount = 0)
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
            val api = GarageApi(h.server.url("/api/").toString(), "test")
            val docs = documentsModel(h)
            val realJobs = JobsModel(JobRepository(api, h.session), CustomerRepository(api, h.session), clearTabs = docs::reset)
            h.act {
                realJobs.bind(h.workspace)
                realJobs.select(OTHER_JOB)
                openCreatedJob(realJobs, docs, JOB_ID)
            }
            val detailState = realJobs.state.value.detail
            assertEquals(JobTab.Documents, detailState?.tab)
            h.act {
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(0)
            }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            assertEquals(1, h.posts("/api/documents/$DOC_ID/links").size)
            h.done(docs, realJobs)
        }
    }

    @Test
    fun recreatingTabDuringUploadPreservesAutoSendAndIncludesFinishedPhoto() {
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
                docs.uploads(1)
            }
            h.waitFor { !docs.state.busy && docs.state.documents != null }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)

            // Simulate rotation / fold / Split toggle: onDispose calls stopChecks(), then queue restarts from null.
            h.act {
                docs.stopChecks()
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(null)
            }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)

            // Upload finishes while/after recreating: uploads(0) fetches PHOTO_1 and sends one receipt with it.
            h.act { docs.uploads(0) }
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            assertTrue(h.bodies("/api/jobs/$JOB_ID/documents").single().contains(PHOTO_1))
            h.done(docs)
        }
    }

    @Test
    fun expiredRenewalFailureAndThrottleAllowExplicitRetryToRecover() {
        var now = baseTime
        var photoMode = "expired"
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    when (photoMode) {
                        "expired" -> json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                        "fail" -> json(503, """{"code":"Server.Unavailable"}""")
                        else -> json(200, "[${savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")}]")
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

            // 1. Automatic renewal fails -> photoRenewalEnded advances so tile offers Retry instead of staying blank.
            photoMode = "fail"
            val endedBefore = docs.state.photoRenewalEnded
            assertTrue(docs.photos.renew(resolved))
            h.waitFor { docs.state.photoRenewalEnded > endedBefore }
            // Automatic error on same URL does not loop.
            now = now.plusSeconds(15)
            assertFalse(docs.photos.renew(resolved))

            // 2. Explicit Retry tap bypasses attemptedUrls and throttle, renews, and updates to renewedUrl.
            photoMode = "ok"
            assertTrue(docs.photos.retry(resolved))
            h.waitFor {
                docs.state.photos
                    .first()
                    .previewUrl == renewedUrl
            }
            h.done(docs)
        }
    }

    @Test
    fun renewalCancelledByPreviewSignalsRetryAndRecoversOnTap() {
        val renewalEntered = CountDownLatch(1)
        val releaseRenewal = CountDownLatch(1)
        var photoCalls = 0
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    photoCalls++
                    when (photoCalls) {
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

                "POST /api/jobs/$JOB_ID/documents/preview" -> {
                    json(200, previewJson(PHOTO_1))
                }

                else -> {
                    null
                }
            }
        }.use { h ->
            val docs = documentsModel(h, now = { baseTime })
            h.act { docs.bind(h.workspace, detail(), documentsHost()) }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 1 }
            val resolved = checkNotNull(imageUrl(validUrl))
            val endedBefore = docs.state.photoRenewalEnded
            assertTrue(docs.photos.renew(resolved))
            assertTrue(renewalEntered.await(3, TimeUnit.SECONDS))

            // Preview cancels the in-flight renewal and signals waiting tiles to offer Retry.
            h.act { docs.preview() }
            releaseRenewal.countDown()
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Preview }
            assertTrue(docs.state.photoRenewalEnded > endedBefore)
            h.act { docs.dismissSheet() }
            assertTrue(docs.photos.retry(resolved))
            h.waitFor {
                docs.state.photos
                    .first()
                    .previewUrl == renewedUrl
            }
            h.done(docs)
        }
    }

    @Test
    fun throttleRefusalDoesNotBurnUrlAndCooldownExpiryTriggersAutoSend() {
        var now = baseTime
        var photoCalls = 0
        var versions = ""
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson(versions))
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    photoCalls++
                    when (photoCalls) {
                        1 -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                        }

                        2 -> {
                            MockResponse
                                .Builder()
                                .code(429)
                                .addHeader("Retry-After", "1")
                                .body("{}")
                                .build()
                        }

                        else -> {
                            json(200, "[${savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")}]")
                        }
                    }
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
            val docs = documentsModel(h, now = { now })
            h.act {
                docs.expectIntake(JOB_ID)
                docs.bind(h.workspace, detail(), documentsHost())
                docs.uploads(null)
            }
            h.waitFor { !docs.state.busy && docs.state.photos.size == 1 }
            // Un-targeted renewal gets 429 (1s Retry-After); cooldown blocks auto-send until it expires.
            assertTrue(docs.photos.renew())
            h.waitFor { docs.state.retryAt != null }
            val resolved = checkNotNull(imageUrl(validUrl))
            // Refused during cooldown/throttle -> must NOT burn resolved in attemptedUrls.
            assertFalse(docs.photos.renew(resolved))
            // Uploads settle while cooling down; auto-send must run as soon as cooldown expires.
            h.act { docs.uploads(0) }
            assertEquals(0, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.waitFor { !docs.state.busy && docs.state.sheet is DocumentSheet.Created }
            assertEquals(1, h.posts("/api/jobs/$JOB_ID/documents").size)
            h.done(docs)
        }
    }

    @Test
    fun throttleRefusalDoesNotBurnExpiredUrl() {
        var now = baseTime
        var photoCalls = 0
        JobsHarness { request ->
            when (route(request)) {
                "GET /api/jobs/$JOB_ID/documents" -> {
                    json(200, documentsJson())
                }

                "GET /api/jobs/$JOB_ID/photos" -> {
                    photoCalls++
                    if (photoCalls <= 2) {
                        json(200, "[${savedPhotoJson(PHOTO_1, validUrl, "2026-12-26T18:00:10Z")}]")
                    } else {
                        json(200, "[${savedPhotoJson(PHOTO_1, renewedUrl, "2026-12-26T18:10:00Z")}]")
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
            // Background renew runs at t=0 and finishes with unchanged URL.
            val endedBefore = docs.state.photoRenewalEnded
            assertTrue(docs.photos.renew())
            h.waitFor { docs.state.photoRenewalEnded > endedBefore }
            // Error within 10s throttle is refused, and must NOT burn resolved in attemptedUrls.
            now = now.plusSeconds(3)
            assertFalse(docs.photos.renew(resolved))
            // After 10s throttle passes, automatic renew(resolved) succeeds!
            now = now.plusSeconds(10)
            assertTrue(docs.photos.renew(resolved))
            h.waitFor {
                docs.state.photos
                    .first()
                    .previewUrl == renewedUrl
            }
            h.done(docs)
        }
    }
}

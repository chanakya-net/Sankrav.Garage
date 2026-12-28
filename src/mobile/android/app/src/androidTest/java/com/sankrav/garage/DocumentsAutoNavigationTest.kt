package com.sankrav.garage

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.SavedStateHandle
import androidx.room.Room
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.db.GarageDatabase
import com.sankrav.garage.core.outbox.Outbox
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.alerts.AlertTaps
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.documents.DocumentSheet
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.jobs.JobTab
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.notes.NotesModel
import com.sankrav.garage.features.photos.PhotosModel
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.work.WorkModel
import com.sankrav.garage.features.workshop.WorkshopModel
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** Verifies WindowContent navigation rules for the automatic first intake receipt across resize, fold and leave. */
internal class DocumentsAutoNavigationTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val services = (context.applicationContext as GarageApplication).services
    private val phone = DpSize(360.dp, 800.dp)
    private val unfolded = DpSize(960.dp, 840.dp)
    private val book = Fold(DpRect(465.dp, 0.dp, 495.dp, 840.dp), vertical = true)
    private val cleanup = mutableListOf<AutoCloseable>()

    private var size by mutableStateOf(phone)
    private var fold by mutableStateOf<Fold?>(null)
    private var state by mutableStateOf(GarageState(appearance = Appearance()))

    @After
    fun tearDown() = cleanup.forEach { it.close() }

    private class Harness(
        val fixture: JobsFixture,
        val db: GarageDatabase,
        val features: FeatureModels,
        val upload: OutboxItem,
        private val scope: CoroutineScope,
    ) : AutoCloseable {
        val docs: DocumentsModel get() = features.tabs.documents
        val jobs: JobsModel get() = features.jobs
        val receiptPosts: Int get() = fixture.server.requests.count { it == "POST /api/jobs/$SHOWN_JOB/documents" }
        val linkPosts: Int get() = fixture.server.requests.count { it == "POST /api/documents/$DOC_ID/links" }

        fun finishUpload() = runBlocking { db.outbox().delete(upload) }

        override fun close() {
            scope.cancel()
            db.close()
            fixture.close()
        }
    }

    private class ServerState {
        var versions = ""
        var photoUploaded = false
    }

    private fun startHarness(): Harness {
        val serverState = ServerState()
        val fixture = createFixture(serverState)
        val db = Room.inMemoryDatabaseBuilder(context, GarageDatabase::class.java).allowMainThreadQueries().build()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val features = buildFeatures(fixture, db, scope)
        // The first visit to Photos asks for permissions. The system dialog would cover the app and hide its Compose tree.
        features.tabs.photos.promptedForPhotos = true
        val upload =
            OutboxItem(
                id = "photo-upload-1",
                ownerKey = fixture.workspace.scope.ownerKey,
                memberId = fixture.workspace.memberId,
                jobId = SHOWN_JOB,
                itemType = OutboxType.PHOTO,
                state = OutboxState.UPLOADING,
                createdAtEpochMs = 1_000L,
            )
        runBlocking { db.outbox().insert(upload) }
        val harness = Harness(fixture, db, features, upload, scope).also { cleanup += it }
        mount(harness)
        compose.runOnUiThread {
            harness.jobs.bind(fixture.workspace)
            openCreatedJob(harness.jobs, harness.docs, SHOWN_JOB)
        }
        compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag("job-documents").fetchSemanticsNodes().isNotEmpty() }
        compose.waitUntil(TIMEOUT_MS) { !harness.docs.state.busy && harness.docs.state.documents != null }
        serverState.photoUploaded = true
        return harness
    }

    private fun createFixture(serverState: ServerState): JobsFixture =
        JobsFixture(
            FakeGarage { method, path ->
                when ("$method $path") {
                    "GET /api/jobs" -> 200 to bookOf(listOf(summary(SHOWN_JOB, "MH12AB1234", "Ravi Kumar", "Maruti Swift")))
                    "GET /api/jobs/$SHOWN_JOB" -> 200 to shownDetail(status = "Open", allowed = """"InProgress"""")
                    "GET /api/jobs/$SHOWN_JOB/history" -> 200 to "[]"
                    "GET /api/jobs/$SHOWN_JOB/messages" -> 200 to MESSAGES_JSON
                    "GET /api/jobs/$SHOWN_JOB/documents" -> 200 to documentsPayload(serverState.versions)
                    "GET /api/jobs/$SHOWN_JOB/photos" -> 200 to if (serverState.photoUploaded) "[$PHOTO_JSON]" else "[]"
                    "POST /api/jobs/$SHOWN_JOB/documents" -> 201 to VERSION_JSON.also { serverState.versions = it }
                    "POST /api/documents/$DOC_ID/links" -> 201 to CREATED_LINK_JSON
                    "GET /api/alerts" -> 200 to """{"unreadCount":0,"alerts":[]}"""
                    else -> null
                }
            },
            "Adviser",
        )

    private fun buildFeatures(
        fixture: JobsFixture,
        db: GarageDatabase,
        scope: CoroutineScope,
    ): FeatureModels {
        val api = GarageApi(fixture.server.baseUrl, "test")
        val outbox = Outbox(context, db, fixture.session, api, scope)
        val docs = DocumentsModel(api, fixture.session, services.journal, services.pdfs)
        val tabs =
            JobFeatures(
                PhotosModel(services, SavedStateHandle()),
                NotesModel(outbox),
                WorkModel(api, fixture.session, services.journal),
                docs,
                outbox,
            ) { services.photos.images }
        val jobs = JobsModel(JobRepository(api, fixture.session), CustomerRepository(api, fixture.session), clearTabs = tabs::reset)
        val alerts = AlertsModel(AlertRepository(api, fixture.session), fixture.session, MutableStateFlow(false))
        return FeatureModels(
            auth = AuthModel(services.auth),
            workshop = WorkshopModel(services.workshops, fixture.session, SavedStateHandle()),
            jobs = jobs,
            intake = IntakeModel(services.customers, services.drafts, services.intake),
            tabs = tabs,
            shell = ShellFeatures(alerts, StaffModel(api, fixture.session), services.push, AlertTaps(SavedStateHandle())),
        )
    }

    private fun mount(harness: Harness) {
        size = phone
        fold = null
        state = GarageState(appearance = Appearance(), session = SessionState.Active(harness.fixture.workspace))
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(size)) {
                GarageTheme(state.appearance ?: Appearance()) {
                    WindowContent(state, ::dispatch, harness.features, fold)
                }
            }
        }
    }

    private fun dispatch(action: ShellAction) {
        state =
            when (action) {
                is ShellAction.Navigate -> state.copy(destination = action.destination)
                else -> state
            }
    }

    @Test
    fun resizeAndFoldDuringUploadStillAutoSendsOneReceipt() {
        val h = startHarness()
        assertEquals(0, h.receiptPosts)
        compose.runOnIdle {
            size = unfolded
            fold = book
        }
        compose.waitForIdle()
        compose.runOnIdle {
            size = phone
            fold = null
        }
        compose.waitForIdle()
        assertEquals(0, h.receiptPosts)
        h.finishUpload()
        compose.waitUntil(TIMEOUT_MS) { !h.docs.state.busy && h.docs.state.sheet is DocumentSheet.Created }
        assertEquals(1, h.receiptPosts)
        assertEquals(1, h.linkPosts)
        val photos = h.docs.state.photos
        assertTrue(photos.any { it.id == PHOTO_ID })
    }

    @Test
    fun switchingJobTabCancelsAutoSend() {
        val h = startHarness()
        assertEquals(0, h.receiptPosts)
        compose.runOnUiThread { h.jobs.selectTab(JobTab.Photos) }
        compose.waitForIdle()
        h.finishUpload()
        compose.runOnUiThread { h.jobs.selectTab(JobTab.Documents) }
        compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag("job-documents").fetchSemanticsNodes().isNotEmpty() }
        compose.waitUntil(TIMEOUT_MS) { !h.docs.state.busy && h.docs.state.photos.size == 1 }
        assertEquals(0, h.receiptPosts)
    }

    @Test
    fun navigatingToAlertsCancelsAutoSend() {
        val h = startHarness()
        assertEquals(0, h.receiptPosts)
        compose.runOnIdle { dispatch(ShellAction.Navigate(Destination.Alerts)) }
        compose.waitForIdle()
        h.finishUpload()
        compose.runOnIdle { dispatch(ShellAction.Navigate(Destination.Jobs)) }
        compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag("job-documents").fetchSemanticsNodes().isNotEmpty() }
        compose.waitUntil(TIMEOUT_MS) { !h.docs.state.busy && h.docs.state.photos.size == 1 }
        assertEquals(0, h.receiptPosts)
    }

    private companion object {
        const val TIMEOUT_MS = 10_000L
        const val DOC_ID = "e0000000-0000-0000-0000-00000000000e"
        const val LINK_ID = "f0000000-0000-0000-0000-00000000000f"
        const val PHOTO_ID = "10000000-0000-0000-0000-000000000001"
        const val MEMBER = "a0000000-0000-0000-0000-00000000000a"
        const val MESSAGES_JSON = """{"enabled":false,"messages":[],"options":[]}"""
        const val PHOTO_JSON =
            """{"id":"$PHOTO_ID","jobId":"$SHOWN_JOB","memberId":"$MEMBER","kind":"Outside","width":8,"height":6,""" +
                """"bytes":3,"takenAt":"2026-12-17T00:00:00Z","takenAtSource":"Device","locationSource":"None",""" +
                """"uploadedAt":"2026-12-17T00:00:01Z","phoneClockLooksWrong":false,"takenByName":"Asha",""" +
                """"viewUrl":"https://test.invalid/a","previewUrl":"https://test.invalid/b","linksExpireAt":"2099-12-17T00:10:00Z"}"""
        const val VERSION_JSON =
            """{"id":"$DOC_ID","jobId":"$SHOWN_JOB","kind":"Intake","version":1,"language":"hi-IN","photoCount":1,""" +
                """"pdfReady":true,"createdAt":"2026-12-16T04:30:00Z","createdByName":"Asha","links":[]}"""
        const val CREATED_LINK_JSON =
            """{"id":"$LINK_ID","documentId":"$DOC_ID","url":"https://share.test.invalid/d/abc",""" +
                """"recipientEmailMasked":"+91 •••••• 0000","codeEmailStatus":"Queued",""" +
                """"endsAt":"2099-01-01T00:00:00Z","linkSentByWhatsApp":true}"""

        fun documentsPayload(versions: String) =
            """{"jobId":"$SHOWN_JOB","defaultLanguage":"hi-IN",""" +
                """"linkDefaults":{"linkDefaultDays":7,"deleteAfterDeliveryDefault":false,"deleteAfterDeliveryDays":3},""" +
                """"versions":[$versions]}"""
    }
}

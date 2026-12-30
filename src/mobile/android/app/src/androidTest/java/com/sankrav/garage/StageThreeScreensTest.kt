package com.sankrav.garage

import android.graphics.Bitmap
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isRoot
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.alerts.AlertRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.features.alerts.AlertsModel
import com.sankrav.garage.features.alerts.AlertsScreen
import com.sankrav.garage.features.documents.DocumentsHost
import com.sankrav.garage.features.documents.DocumentsModel
import com.sankrav.garage.features.documents.DocumentsTab
import com.sankrav.garage.features.staff.StaffModel
import com.sankrav.garage.features.staff.StaffScreen
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.GarageTheme
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.resolveLayout
import kotlinx.coroutines.flow.MutableStateFlow
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import java.io.File

/** Screens 13, 15 and 16 against a loopback API, on a phone and unfolded, light and dark, and at twice the text size. */
internal class StageThreeScreensTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val phone = DpSize(360.dp, 800.dp)
    private val unfolded = DpSize(884.dp, 784.dp)
    private var size by mutableStateOf(phone)
    private var dark by mutableStateOf(false)
    private var scale by mutableFloatStateOf(1f)
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val services = (context.applicationContext as GarageApplication).services
    private val fixtures = mutableListOf<AutoCloseable>()

    @After
    fun closeFixtures() = fixtures.forEach { it.close() }

    private fun fixture(
        role: String,
        route: (String, String) -> Pair<Int, String>?,
    ) = JobsFixture(FakeGarage(route), role).also { fixtures += it }

    private fun api(fixture: JobsFixture) = GarageApi(fixture.server.baseUrl, "test")

    private fun frame(content: @Composable () -> Unit) =
        compose.setGarageContent {
            val config = DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.FontScale(scale)
            DeviceConfigurationOverride(config) {
                GarageTheme(Appearance(mode = if (dark) Brightness.Dark else Brightness.Light)) {
                    CompositionLocalProvider(LocalAdaptiveLayout provides resolveLayout(size, null, scale)) {
                        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) { content() }
                    }
                }
            }
        }

    private fun waitFor(tag: String) = compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    private fun shot(name: String) {
        compose.waitForIdle()
        val bitmap = compose.onNode(isRoot()).captureToImage().asAndroidBitmap()
        val directory = File(context.filesDir, SHOTS).apply { mkdirs() }
        File(directory, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, FULL_QUALITY, it) }
    }

    @Test
    fun alertsListUnreadFirstAndOpenTheirJob() {
        val fixture =
            fixture("Adviser") { method, path ->
                when ("$method $path") {
                    "GET /api/alerts" -> 200 to ALERTS
                    "POST /api/alerts/$ALERT/read" -> 204 to ""
                    else -> null
                }
            }
        val push = MutableStateFlow(false)
        val model = AlertsModel(AlertRepository(api(fixture), fixture.session), fixture.session, push)
        val opened = mutableListOf<String>()
        compose.runOnUiThread { model.foreground(fixture.workspace) }
        frame { AlertsScreen(model, polling = true) { alert -> model.open(alert) { opened += it } } }
        waitFor("alert-row")
        compose.onNodeWithTag("alerts-read-all").assertIsEnabled()
        shot("alerts-phone-light")
        compose.runOnIdle { dark = true }
        shot("alerts-phone-dark")
        compose.runOnIdle {
            dark = false
            scale = 2f
        }
        shot("alerts-phone-2x")
        compose.onAllNodesWithTag("alert-row")[0].performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf(SHOWN_JOB), opened) }
        compose.runOnIdle { model.background() }
    }

    @Test
    fun staffSettingsUseAHubOnAPhoneAndPanesWhenUnfolded() {
        val fixture =
            fixture("Owner") { method, path ->
                when ("$method $path") {
                    "GET /api/workshops/$WORKSHOP" -> 200 to PROFILE
                    "GET /api/workshops/$WORKSHOP/members" -> 200 to MEMBERS
                    "GET /api/workshops/$WORKSHOP/invitations" -> 200 to "[]"
                    "GET /api/workshop/document-settings" -> 200 to DOC_SETTINGS
                    "GET /api/workshop/work-settings" -> 200 to WORK_SETTINGS
                    "GET /api/favourites" -> 200 to "[]"
                    else -> null
                }
            }
        val model = StaffModel(api(fixture), fixture.session)
        frame { StaffScreen(model, fixture.workspace, remember { SnackbarHostState() }) }
        waitFor("staff-section-Team")
        compose.onNodeWithTag("staff-section-Team").performClick()
        waitFor("staff-member")
        assertEquals(2, compose.onAllNodesWithTag("staff-member").fetchSemanticsNodes().size)
        // The signed-in Owner is the last Owner: only the mechanic can be removed.
        assertEquals(1, compose.onAllNodesWithTag("staff-remove").fetchSemanticsNodes().size)
        compose.onNodeWithTag("staff-back").assertIsEnabled()
        shot("staff-phone-light")
        compose.runOnIdle { dark = true }
        shot("staff-phone-dark")
        compose.runOnIdle {
            dark = false
            size = unfolded
        }
        waitFor("staff-sections")
        shot("staff-unfolded-light")
        compose.runOnIdle { size = phone }
        compose.onNodeWithTag("staff-back").performClick()
        compose.onNodeWithTag("staff-section-Ageing").performClick()
        waitFor("staff-ageing-save")
        compose.runOnIdle { scale = 2f }
        shot("staff-ageing-phone-2x")
    }

    @Test
    fun documentsShowFrozenVersionsAndOpenTheShareForm() {
        val fixture =
            fixture("Adviser") { method, path ->
                when ("$method $path") {
                    "GET /api/jobs/$SHOWN_JOB/documents" -> 200 to DOCUMENTS
                    "GET /api/jobs/$SHOWN_JOB/photos" -> 200 to "[]"
                    else -> null
                }
            }
        val model = DocumentsModel(api(fixture), fixture.session, services.journal, services.pdfs)
        val job = garageJson.decodeFromString<JobDetailDto>(shownDetail())
        var openedPhotos = false
        val host = DocumentsHost({}, {}, {}, {}) { openedPhotos = true }
        frame { DocumentsTab(model, fixture.workspace, job, host, services.photos.images) }
        waitFor("receipt-add-photo")
        compose.onNodeWithTag("receipt-add-photo").performClick()
        compose.runOnIdle { assertEquals(true, openedPhotos) }
        waitFor("version-1")
        waitFor("link-row")
        shot("documents-phone-light")
        compose.runOnIdle { dark = true }
        shot("documents-phone-dark")
        compose.runOnIdle {
            dark = false
            scale = 2f
        }
        shot("documents-phone-2x")
        compose.runOnIdle { scale = 1f }
        compose.onNodeWithTag("link-share").performScrollTo().performClick()
        waitFor("link-sheet")
        compose.onNode(hasTestTag("link-create")).assertExists()
        shot("documents-share-sheet")
        compose.runOnIdle { model.reset() }
    }

    private companion object {
        const val TIMEOUT_MS = 10_000L
        const val SHOTS = "stage3-shots"
        const val FULL_QUALITY = 100
        const val WORKSHOP = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
        const val ALERT = "a1000000-0000-0000-0000-000000000001"
        const val DOC = "e0000000-0000-0000-0000-00000000000e"
        const val ALERTS =
            """
            {"unreadCount":1,"alerts":[
            {"id":"$ALERT","jobId":"$SHOWN_JOB","jobNumber":"J-0042","registration":"MH12AB1234","kind":"ApprovalAnswered",
            "approvedCount":2,"declinedCount":1,"estimateVersion":2,"customerComment":"Please call before the clutch work",
            "createdAt":"2026-12-17T04:30:00Z"},
            {"id":"a2000000-0000-0000-0000-000000000002","jobId":"$SHOWN_JOB","jobNumber":"J-0040","registration":"KA05MN4321",
            "kind":"ApprovalRequestExpired","estimateVersion":1,"createdAt":"2026-12-16T04:30:00Z","readAt":"2026-12-16T05:00:00Z"}]}
            """
        const val PROFILE =
            """
            {"id":"$WORKSHOP","name":"Sharma Motors","phone":"9876543210","address":"Pune","timeZone":"Asia/Kolkata",
            "documentLanguage":"mr-IN","createdAt":"2026-01-01T00:00:00Z","jobAgeingDays":7}
            """
        const val MEMBERS =
            """
            [{"memberId":"a0000000-0000-0000-0000-00000000000a","staffUserId":"11111111-1111-1111-1111-111111111111",
            "displayName":"Asha","email":"asha@example.test","role":"Owner","status":"Active","createdAt":"2026-01-01T00:00:00Z"},
            {"memberId":"b0000000-0000-0000-0000-00000000000b","staffUserId":"22222222-2222-2222-2222-222222222222",
            "displayName":"Suresh","phone":"9876500000","role":"Mechanic","status":"Active","createdAt":"2026-02-01T00:00:00Z"}]
            """
        const val DOC_SETTINGS = """{"linkDefaultDays":7,"deleteAfterDeliveryDefault":false,"deleteAfterDeliveryDays":3}"""
        const val WORK_SETTINGS = """{"approvalLinkDays":3,"hidePricesFromMechanics":false}"""
        const val DOCUMENTS =
            """
            {"jobId":"$SHOWN_JOB","defaultLanguage":"hi-IN",
            "linkDefaults":{"linkDefaultDays":7,"deleteAfterDeliveryDefault":false,"deleteAfterDeliveryDays":3},
            "versions":[{"id":"$DOC","jobId":"$SHOWN_JOB","kind":"Intake","version":1,"language":"hi-IN","photoCount":2,
            "pdfReady":true,"createdAt":"2026-12-14T05:00:00Z","createdByName":"Asha","links":[
            {"id":"f0000000-0000-0000-0000-00000000000f","documentId":"$DOC","recipientEmailMasked":"r***@example.test",
            "codeEmailStatus":"Sent","isLocked":false,"lockedUntilResend":false,"expiresAt":"2099-01-01T00:00:00Z",
            "endsAt":"2099-01-01T00:00:00Z","createdAt":"2026-12-14T05:05:00Z","createdByName":"Asha"}]}]}
            """
    }
}

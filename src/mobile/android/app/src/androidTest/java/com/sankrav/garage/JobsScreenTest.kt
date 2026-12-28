package com.sankrav.garage

import android.graphics.Bitmap
import android.view.View
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertHasClickAction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasAnyDescendant
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isRoot
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.test.then
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.features.jobs.JobsRoute
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.resolveLayout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.File

internal class JobsScreenTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val phone = DpSize(360.dp, 800.dp)
    private val unfolded = DpSize(884.dp, 784.dp)
    private var size by mutableStateOf(phone)
    private var fold by mutableStateOf<Fold?>(null)
    private var appearance by mutableStateOf(Appearance(mode = Brightness.Light))
    private var fontScale by mutableFloatStateOf(1f)
    private val fixtures = mutableListOf<AutoCloseable>()
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private var view: View? = null

    @After
    fun close() = fixtures.forEach { it.close() }

    private fun open(
        role: String = "Adviser",
        rows: List<String> = sampleBook(),
        detailJson: String = shownDetail(),
    ): JobsFixture {
        val server = dashboardServer(rows, detailJson)
        val fixture = JobsFixture(server, role).also(fixtures::add)
        compose.setGarageContent {
            val config = DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.FontScale(fontScale)
            DeviceConfigurationOverride(config) {
                GarageTheme(appearance) {
                    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                        BoxWithConstraints(Modifier.fillMaxSize()) {
                            val layout = resolveLayout(DpSize(maxWidth, maxHeight), fold, LocalDensity.current.fontScale)
                            val list = layout.list
                            val detail = layout.detail
                            val area =
                                if (list != null &&
                                    detail != null
                                ) {
                                    DpRect(list.left, list.top, detail.right, detail.bottom)
                                } else {
                                    layout.primary
                                }
                            CompositionLocalProvider(LocalAdaptiveLayout provides layout) {
                                view = LocalView.current
                                Box(Modifier.offset(area.left, area.top).size(area.width, area.height)) {
                                    JobsRoute(fixture.model, fixture.workspace, onNewJob = {})
                                }
                            }
                        }
                    }
                }
            }
        }
        compose.waitUntil(TIMEOUT_MS) { fixture.model.state.value.book.book != null }
        return fixture
    }

    private fun waitFor(tag: String) = compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    private fun openShownJob() {
        compose.onNodeWithTag("job-" + SHOWN_JOB).performClick()
        waitFor("job-detail")
    }

    private fun showHistory() {
        compose.onNodeWithTag("tab-History").performScrollTo().performClick()
    }

    private fun details() {
        compose.onNodeWithTag("job-options").performClick()
        waitFor("dial")
    }

    private fun resize(
        next: DpSize,
        hinge: Fold? = null,
    ) {
        compose.runOnIdle {
            size = next
            fold = hinge
        }
        compose.waitForIdle()
    }

    @Test
    fun identityRemainsPinnedWhileDetailsScrollOnPhoneAndFold() {
        open()
        openShownJob()
        showHistory()
        waitFor("history")
        val fixed = listOf("job-identity", "job-back", "job-options")
        val bounds = fixed.map { compose.onNodeWithTag(it).fetchSemanticsNode().boundsInRoot }
        val start =
            compose
                .onNodeWithTag("tab-History")
                .fetchSemanticsNode()
                .boundsInRoot.top
        compose.onNodeWithTag("job-scroll").performTouchInput { swipeUp() }
        compose.waitForIdle()
        assertTrue(
            compose
                .onNodeWithTag("tab-History")
                .fetchSemanticsNode()
                .boundsInRoot.top == start,
        )
        assertEquals(
            bounds,
            fixed.map {
                compose
                    .onNodeWithTag(it)
                    .assertIsDisplayed()
                    .fetchSemanticsNode()
                    .boundsInRoot
            },
        )
        compose.onNodeWithText("Maruti Swift", substring = true).assertIsDisplayed()
        resize(unfolded)
        val pinned = compose.onNodeWithTag("job-identity").fetchSemanticsNode().boundsInRoot
        compose.onNodeWithTag("job-scroll").performTouchInput { swipeUp() }
        compose.waitForIdle()
        assertEquals(pinned, compose.onNodeWithTag("job-identity").fetchSemanticsNode().boundsInRoot)
        compose.onNodeWithTag("job-options").assertIsDisplayed()
        compose.onNodeWithTag("tab-Intake").performClick()
        compose.onNodeWithTag("edit-intake").performScrollTo().performClick()
        waitFor("save-intake")
        compose.onNodeWithTag("job-identity").assertIsDisplayed()
    }

    @Test
    fun completedJobOffersOnlyReopenForManager() {
        open(role = "Manager", detailJson = shownDetail("WorkComplete", "\"InProgress\""))
        openShownJob()
        details()
        compose.onNodeWithTag("move-InProgress").assertIsDisplayed()
        compose.onNodeWithTag("assign").assertDoesNotExist()
        compose.onNodeWithTag("delay").assertDoesNotExist()
        compose.onNodeWithTag("job-edit-customer").assertDoesNotExist()
        compose.onNodeWithTag("edit-intake").assertDoesNotExist()
        compose.onNodeWithTag("dial").assertIsDisplayed()
    }

    @Test
    fun staleServerMoveCannotLetAdviserReopenCompletedJob() {
        val fixture = open(role = "Adviser", detailJson = shownDetail("WorkComplete", "\"InProgress\""))
        openShownJob()
        details()
        compose.onNodeWithTag("move-InProgress").assertDoesNotExist()
        compose.onNodeWithTag("assign").assertDoesNotExist()
        compose.runOnIdle { fixture.model.moveStatus(com.sankrav.garage.core.api.JobWorkStatus.InProgress) }
        assertTrue(fixture.server.requests.none { it.startsWith("POST") })
    }

    @Test
    fun foldKeepsSelectionAndTab() {
        val fixture = open()
        openShownJob()
        showHistory()
        waitFor("history")
        resize(unfolded)
        compose.onNodeWithTag("job-detail").assertIsDisplayed()
        compose.onNodeWithTag("job-list").assertIsDisplayed()
        compose.onNodeWithTag("job-" + SHOWN_JOB).assertIsSelected()
        compose.onNodeWithTag("tab-History").assertIsSelected()
        compose.onNodeWithTag("job-back").assertDoesNotExist()
        resize(unfolded, Fold(DpRect(442.dp, 0.dp, 442.dp, 784.dp), vertical = true))
        compose.onNodeWithTag("tab-History").assertIsSelected()
        resize(phone)
        compose.onNodeWithTag("job-back").assertIsDisplayed()
        compose.onNodeWithTag("tab-History").assertIsSelected()
        assertEquals(SHOWN_JOB, fixture.model.state.value.selectedId)
        assertEquals(1, fixture.server.requests.count { it == "GET /api/jobs/" + SHOWN_JOB })
    }

    @Test
    fun newJobAndJobNumbersReadProperly() {
        open()
        val newJob = context.getString(R.string.jobs_new_job)
        val button =
            compose
                .onNodeWithTag("new-job")
                .assertIsDisplayed()
                .fetchSemanticsNode()
                .boundsInRoot
        val list = compose.onNodeWithTag("job-list").fetchSemanticsNode().boundsInRoot
        assertTrue(button.bottom <= list.bottom + 1f && button.top > list.top)
        compose.onNodeWithTag("new-job").assertTextContains(newJob).assertHasClickAction()
        compose.onNodeWithText("#" + SHOWN_NUMBER, substring = true).assertIsDisplayed()
        openShownJob()
        compose.onNodeWithText("#" + SHOWN_NUMBER, substring = true).assertIsDisplayed()
    }

    @Test
    fun historyShowsFirstValuesPlainAndNamesTheZoneOnce() {
        open()
        openShownJob()
        showHistory()
        waitFor("history")
        // The assignment was made from nobody: no struck-through Unassigned, just the new name.
        compose.onAllNodesWithText(context.getString(R.string.jobs_unassigned)).assertCountEquals(0)
        compose.onAllNodesWithText("GMT", substring = true).assertCountEquals(0)
        compose.onNodeWithText(context.getString(R.string.jobs_history_times_in, "").trim(), substring = true).assertIsDisplayed()
    }

    @Test
    fun keyboardNeverHidesTheSaveRow() {
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val setting = "settings put secure show_ime_with_hard_keyboard"
        // Devices and emulators with a hardware keyboard otherwise never show the soft keyboard at all.
        automation.executeShellCommand("$setting 1").close()
        try {
            open()
            openShownJob()
            compose.onNodeWithTag("edit-intake").performScrollTo().performClick()
            waitFor("save-intake")
            compose.onNodeWithTag("odometer").performClick()
            compose.waitUntil(KEYBOARD_MS) { imeHeight() > 0 }
            compose.waitForIdle()
            val window = checkNotNull(view).rootView.height
            val save = compose.onNodeWithTag("save-intake").fetchSemanticsNode().boundsInWindow
            assertTrue("save row bottom ${save.bottom} under keyboard ${window - imeHeight()}", save.bottom <= window - imeHeight() + 1)
            compose.onNodeWithTag("save-intake").assertIsDisplayed()
            // The keyboard must not collapse the layout: the job stays open in the same pane.
            compose.onNodeWithTag("job-detail").assertExists()
        } finally {
            automation.executeShellCommand("$setting 0").close()
        }
    }

    private fun imeHeight(): Int = view?.let { ViewCompat.getRootWindowInsets(it)?.getInsets(WindowInsetsCompat.Type.ime())?.bottom } ?: 0

    @Test
    fun overviewStaysVisibleAcrossFiltersAndSearch() {
        open()
        waitFor("workshop-overview")
        compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        compose.onNodeWithText(context.getString(R.string.jobs_filter_all)).performClick()
        compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        compose.onNodeWithTag("mine-filter").performClick()
        compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        compose.onNodeWithTag("job-search").performTextReplacement("MH12")
        compose.onNodeWithTag("job-search").assertTextContains("MH12")
        compose.onNodeWithTag("workshop-overview").assertExists()
        compose.onNodeWithTag("job-search").performTextReplacement("")
    }

    @Test
    fun statusStripReachesTheFormerSheetOptions() {
        open()
        waitFor("workshop-overview")
        val strip = compose.onNodeWithTag("status-filter")
        listOf(R.string.jobs_status_draft, R.string.jobs_status_delivered, R.string.jobs_status_cancelled).forEach { label ->
            val text = hasText(context.getString(label))
            strip.performScrollToNode(text)
            compose.onNode(hasAnyAncestor(hasTestTag("status-filter")) and text).performClick().assertIsSelected()
            compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        }
    }

    @Test
    fun overviewTilesFilterTheJobBook() {
        open()
        waitFor("workshop-overview")
        val overview = hasAnyAncestor(hasTestTag("workshop-overview"))
        listOf(
            R.string.jobs_status_in_progress,
            R.string.jobs_delay_waiting_for_parts,
            R.string.jobs_status_work_complete,
            R.string.jobs_filter_active,
        ).forEach { label ->
            val tile = compose.onNode(overview and hasText(context.getString(label)))
            tile.performClick().assertIsSelected()
            val expected = if (label == R.string.jobs_status_work_complete) id(3) else SHOWN_JOB
            waitFor("job-" + expected)
            compose.onNodeWithTag("job-" + expected).assertIsDisplayed()
            if (label == R.string.jobs_status_work_complete) compose.onNodeWithTag("job-" + SHOWN_JOB).assertDoesNotExist()
            compose.onNodeWithTag("job-search").assertIsDisplayed()
            compose.onNodeWithTag("mine-filter").assertIsDisplayed()
        }
    }

    @Test
    fun refreshKeepsCountdownAndRowsDuringCooldown() {
        val fixture = open()
        fixture.server.limitJobs = true
        compose.runOnIdle { fixture.model.refresh() }
        waitFor("book-stale")
        compose.runOnIdle { fixture.model.refresh() }
        compose.onNodeWithTag("book-stale").assertIsDisplayed()
        compose.onNodeWithTag("job-" + SHOWN_JOB).assertIsDisplayed()
        assertTrue(fixture.model.state.value.book.refreshing)
    }

    @Test
    fun capHintShownAtTwoHundred() {
        open(rows = List(CAP) { summary(id(it + 10), "KA01AB" + (1000 + it), "Customer " + it, "Maruti Alto") })
        waitFor("cap-hint")
        compose.onNodeWithTag("workshop-overview").assertDoesNotExist()
        compose.onNodeWithTag("cap-hint").assertIsDisplayed()
    }

    @Test
    fun mechanicHasNoNewJobOrMyJobs() {
        open(role = "Mechanic")
        compose.onNodeWithText(context.getString(R.string.dashboard_your_jobs)).assertIsDisplayed()
        compose.onNodeWithTag("status-filter").assertIsDisplayed()
        compose.onNodeWithTag("new-job").assertDoesNotExist()
        compose.onNodeWithTag("mine-filter").assertDoesNotExist()
        openShownJob()
        details()
        compose.onNodeWithTag("job-edit-customer").assertDoesNotExist()
    }

    @Test
    fun latestPermissionCanHideTheCustomerPencilForDeskStaff() {
        val fixture = open()
        openShownJob()
        details()
        compose.onNodeWithTag("job-edit-customer").assertIsDisplayed()
        compose.runOnIdle {
            fixture.model.customerPermission(SHOWN_JOB, false)
            fixture.model.editCustomer()
        }
        compose.onNodeWithTag("job-edit-customer").assertDoesNotExist()
        assertTrue(fixture.server.requests.none { it.startsWith("GET /api/customers/") })
    }

    @Test
    fun jobPencilEditsCurrentCustomerAndReturnsToTheSameJobAfterFolding() {
        val fixture = open()
        openShownJob()
        details()
        compose.onNodeWithTag("job-edit-customer").assertIsDisplayed().performClick()
        waitFor("customer-name")
        compose.onNodeWithTag("customer-name").assertTextContains("Current contact")
        compose.onNodeWithTag("customer-phone").assertTextContains("9123456789")
        compose.onNodeWithTag("customer-email").performTextReplacement("owner@example.test")
        resize(unfolded)
        compose.onNodeWithTag("customer-email").assertTextContains("owner@example.test")
        compose.onNodeWithTag("save-customer-edit").assertIsDisplayed().performClick()
        compose.waitUntil(TIMEOUT_MS) { fixture.server.requests.count { it == "GET /api/jobs/$SHOWN_JOB" } == 2 }
        assertEquals(1, fixture.server.requests.count { it.startsWith("PATCH /api/customers/") })
        compose.onNodeWithTag("customer-email").assertDoesNotExist()
        compose.onNodeWithTag("job-detail").assertIsDisplayed()
        assertEquals(SHOWN_JOB, fixture.model.state.value.selectedId)
    }

    @Test
    fun cancelAsksBeforeSending() {
        val fixture = open()
        openShownJob()
        details()
        compose.onNodeWithTag("cancel-job").performClick()
        compose.onNodeWithText(context.getString(R.string.jobs_detail_confirm_cancel_title)).assertIsDisplayed()
        compose.onNodeWithText(context.getString(R.string.jobs_detail_keep_job)).performClick()
        compose.waitForIdle()
        assertTrue(fixture.server.requests.none { it.startsWith("POST") })
    }

    @Test
    fun capturesMainScreens() {
        open()
        shot("book-light")
        appearance = Appearance(mode = Brightness.Dark)
        shot("book-dark")
        fontScale = 2f
        shot("book-2x")
        fontScale = 1f
        appearance = Appearance(mode = Brightness.Light)
        openShownJob()
        shot("detail-light")
        appearance = Appearance(mode = Brightness.Dark)
        shot("detail-dark")
        fontScale = 2f
        shot("detail-2x")
        fontScale = 1f
        appearance = Appearance(mode = Brightness.Light)
        showHistory()
        waitFor("history")
        shot("history")
        compose.onNodeWithTag("history").performTouchInput { swipeUp() }
        shot("history-scrolled")
        compose.onNodeWithTag("tab-Intake").performClick()
        compose.onNodeWithTag("edit-intake").performScrollTo().performClick()
        waitFor("save-intake")
        shot("edit-intake")
        compose.onNodeWithTag("odometer").performTextReplacement("40000")
        shot("edit-intake-warning")
        resize(unfolded)
        shot("unfolded-flat")
        resize(unfolded, Fold(DpRect(442.dp, 0.dp, 442.dp, 784.dp), vertical = true))
        shot("unfolded-book")
        resize(unfolded, Fold(DpRect(0.dp, 392.dp, 884.dp, 392.dp), vertical = false))
        shot("tabletop")
        resize(phone)
        showHistory()
        details()
        compose.onNodeWithTag("assign").performScrollTo().performClick()
        waitFor("assignees")
        compose.waitForIdle()
        val sheet = compose.onNodeWithTag("assignees").captureToImage().asAndroidBitmap()
        File(
            File(context.filesDir, SHOTS),
            "assign-sheet.png",
        ).outputStream().use { sheet.compress(Bitmap.CompressFormat.PNG, FULL_QUALITY, it) }
        assertTrue(File(context.filesDir, SHOTS).list().orEmpty().size >= SHOT_COUNT)
    }

    private fun shot(
        name: String,
        within: SemanticsMatcher = hasAnyDescendant(hasTestTag("jobs")),
    ) {
        compose.waitForIdle()
        val bitmap = compose.onNode(isRoot() and within).captureToImage().asAndroidBitmap()
        val directory = File(context.filesDir, SHOTS).apply { mkdirs() }
        File(directory, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, FULL_QUALITY, it) }
    }

    private companion object {
        const val TIMEOUT_MS = 10_000L
        const val KEYBOARD_MS = 15_000L
        const val CAP = 200
        const val SHOTS = "jobs-shots"
        const val SHOT_COUNT = 14
        const val FULL_QUALITY = 100
    }
}

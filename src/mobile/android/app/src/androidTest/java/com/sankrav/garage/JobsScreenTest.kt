package com.sankrav.garage

import android.graphics.Bitmap
import androidx.compose.ui.graphics.asAndroidBitmap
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
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.dp
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.Fold
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

internal class JobsScreenTest : JobsScreenFixture() {
    @Test
    fun estimateExplainsReceiptOnTap() {
        open(detailJson = shownDetail().replace("\"odometerKm\":48210", "\"roughEstimatePaise\":1485000,\"odometerKm\":48210"))
        openShownJob()
        val hint = compose.onNodeWithText(context.getString(R.string.intake_estimate_hint))
        hint.assertDoesNotExist()
        compose.onNodeWithTag("estimate-info").assertIsDisplayed().performClick()
        hint.assertIsDisplayed()
    }

    @Test
    fun statusRevealsDueDateWithoutMovingTabs() {
        open()
        openShownJob()
        val tab = compose.onNodeWithTag("tab-Intake")
        val before = tab.fetchSemanticsNode().boundsInRoot
        compose.onNodeWithTag("job-due").assertDoesNotExist()
        compose.onNodeWithTag("job-status").assertIsDisplayed().performClick()
        compose.onNodeWithTag("job-due").assertIsDisplayed().assertTextContains("2026", substring = true)
        assertEquals(before, tab.fetchSemanticsNode().boundsInRoot)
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
        compose.onNodeWithTag("new-job").assertHasClickAction()
        compose.onNodeWithText(newJob, useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithText("#" + SHOWN_NUMBER, substring = true).assertIsDisplayed()
        openShownJob()
        compose.onNodeWithText("#" + SHOWN_NUMBER, substring = true).assertIsDisplayed()
    }

    @Test
    fun historyGroupsDatesAndShowsLocalTimesAndTransitions() {
        open()
        openShownJob()
        showHistory()
        waitFor("history")
        // An initial assignment has no previous assignee.
        compose.onAllNodesWithText(context.getString(R.string.jobs_unassigned)).assertCountEquals(0)
        compose.onAllNodesWithText("GMT", substring = true).assertCountEquals(0)
        compose.onAllNodesWithText("India Standard Time", substring = true).assertCountEquals(0)
        compose.onAllNodesWithText("14:40").assertCountEquals(2)
        compose.onNodeWithText("Open → In progress").assertDoesNotExist()
        compose.onNodeWithTag("history-expand-h3").performClick()
        compose.onNodeWithText("Open → In progress").assertIsDisplayed()
        compose.onAllNodesWithText("14 Dec 2026").assertCountEquals(1)
        compose.onNodeWithText("10:30").assertIsDisplayed()
        compose.onNodeWithText("10:00").assertIsDisplayed()
    }

    @Test
    fun historyExpandsMultipleChangesWithoutMergingSameMinuteEvents() {
        open()
        openShownJob()
        showHistory()
        waitFor("history-expand-h5")
        compose.onAllNodesWithText("16 Dec 2026").assertCountEquals(1)
        val change = compose.onNodeWithText("Noise → Brake squeak", substring = true)
        change.assertDoesNotExist()
        compose.onNodeWithTag("history-expand-h5").performClick()
        change.assertIsDisplayed()
        compose.onNodeWithText("Inspect brakes", substring = true).assertIsDisplayed()
        compose.onNodeWithTag("history-expand-h3").performClick()
        compose.onNodeWithText("Open → In progress").assertIsDisplayed()
        change.assertIsDisplayed()
        compose.onNodeWithTag("history-expand-h5").performClick()
        change.assertDoesNotExist()
        compose.onNodeWithText("Open → In progress").assertIsDisplayed()
    }

    @Test
    fun keyboardNeverHidesTheSaveRow() {
        val keyboard = SoftKeyboard(compose) { view }
        keyboard.allowed {
            open()
            openShownJob()
            compose.onNodeWithTag("edit-intake").performScrollTo().performClick()
            waitFor("save-intake")
            keyboard.open("odometer")
            keyboard.waitUntilItClears("save-intake")
            compose.onNodeWithTag("save-intake").assertIsDisplayed()
            // The keyboard must not collapse the layout: the job stays open in the same pane.
            compose.onNodeWithTag("job-detail").assertExists()
        }
    }

    @Test
    fun overviewCollapsesAndDeadlineRevealsExactDate() {
        open()
        waitFor("overview-toggle")
        val metric = hasAnyAncestor(hasTestTag("workshop-overview")) and hasText(context.getString(R.string.jobs_filter_active))
        compose.onNodeWithTag("overview-toggle").performClick()
        compose.onNode(metric).assertDoesNotExist()
        compose.onNodeWithTag("job-search").assertIsDisplayed()
        compose.onNodeWithTag("overview-toggle").performClick()
        compose.onNode(metric).assertIsDisplayed()
        compose.onNodeWithTag("call-" + SHOWN_JOB).assertHasClickAction()
        compose.onNodeWithTag("deadline-" + SHOWN_JOB).performClick()
        compose.onNodeWithText("12 Dec 2026", substring = true).assertIsDisplayed()
        compose.onNodeWithTag("job-detail").assertDoesNotExist()
    }

    @Test
    fun overviewStaysVisibleAcrossFiltersAndSearch() {
        open()
        waitFor("workshop-overview")
        compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        val allJobs = context.getString(R.string.jobs_filter_all)
        compose.onNodeWithTag("mine-filter").assertTextContains(allJobs)
        compose.onNode(hasAnyAncestor(hasTestTag("status-filter")) and hasText(allJobs)).performClick()
        compose.onNodeWithTag("workshop-overview").assertIsDisplayed()
        compose.onNodeWithTag("mine-filter").performClick().assertTextContains(context.getString(R.string.jobs_mine))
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
            if (label == R.string.jobs_filter_active) compose.onNodeWithTag("job-" + id(3)).assertDoesNotExist()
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
        const val CAP = 200
        const val SHOTS = "jobs-shots"
        const val SHOT_COUNT = 14
        const val FULL_QUALITY = 100
    }
}

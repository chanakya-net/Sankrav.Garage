package com.sankrav.garage

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.CustomerSheetHost
import com.sankrav.garage.features.intake.IntakeNavigation
import com.sankrav.garage.features.intake.IntakeScreen
import com.sankrav.garage.features.intake.IntakeState
import com.sankrav.garage.features.intake.IntakeStep
import com.sankrav.garage.features.intake.SubmitState
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

internal class IntakeScreenTest {
    @get:Rule
    val compose = createGarageComposeRule()

    @get:Rule
    val responsive = ResponsivenessRule()

    private val actions = RecordingIntakeActions()
    private val sheets = RecordingSheetHandler()
    private var jobBook = 0
    private var size by mutableStateOf(DpSize(360.dp, 800.dp))
    private var fontScale by mutableFloatStateOf(1f)

    private fun show(
        state: IntakeState,
        posture: Fold? = null,
        sheet: CustomerSheet? = null,
    ) {
        compose.setGarageContent {
            Sized {
                GarageTheme {
                    IntakeScreen(
                        state,
                        actions,
                        IntakeNavigation({ actions.calls += "back" }, { actions.calls += "close" }, { jobBook++ }),
                        posture = posture,
                    )
                    CustomerSheetHost(sheet, sheets, "Pai Motors")
                }
            }
        }
    }

    /**
     * A simulated window of [size]. The physical device's system bars and keyboard belong to the real window, not this
     * one, so they are consumed here: otherwise a phone smaller than the simulated window (where the content is scaled
     * down to fit) lets its real insets swallow the whole simulated height.
     */
    @Composable
    private fun Sized(content: @Composable () -> Unit) =
        DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.FontScale(fontScale)) {
            Box(Modifier.fillMaxSize().consumeWindowInsets(WindowInsets.safeDrawing)) { content() }
        }

    @Test
    fun customersSharingAPhoneAreListedSeparately() {
        show(IntakeSamples.picking())
        compose.onNodeWithText("Ravi").assertIsDisplayed()
        compose.onNodeWithText("Meena").assertIsDisplayed()
        compose.onAllNodesWithTag("edit-customer").assertCountEquals(2)
        compose.onAllNodesWithTag("pick-vehicle")[1].performClick()
        compose.runOnIdle { assertEquals("pick:c2:v2", actions.calls.last()) }
    }

    @Test
    fun unconfirmedSubmissionFreezesEditsAndRetriesTheSameJob() {
        show(IntakeSamples.details(SubmitState.Uncertain))
        compose.onNodeWithTag("odometer").assertDoesNotExist()
        compose.onNodeWithContentDescription("KA 01 AB 1234").assertIsDisplayed()
        compose.onNodeWithText("Brakes squeal at low speed").assertExists()
        compose.onNodeWithTag("change-vehicle").assertDoesNotExist()
        compose.onNodeWithTag("submit-notice").assertIsDisplayed()
        compose.onNodeWithTag("open-job").assertTextContains("Try again").performClick()
        compose.runOnIdle { assertEquals(listOf("submit"), actions.calls) }
    }

    @Test
    fun signOutExplainsWhichJobsStayOnThisPhone() {
        val prompt = SignOutPrompt.Ready(PendingWork(unresolvedOperations = 1))
        compose.setGarageContent { GarageTheme { SignOutDialog(prompt, onAction = {}) } }
        compose.onNodeWithText("Jobs not confirmed yet: 1", substring = true).assertIsDisplayed()
        compose.onNodeWithText("Unfinished drafts", substring = true).assertDoesNotExist()
    }

    @Test
    fun earlierRecordsWithoutASummaryStillOfferSameJobRetry() {
        val state = IntakeSamples.details(SubmitState.Uncertain)
        val draft = state.draft!!.copy(customerName = null, customerPhone = null, registrationNumber = null, makeModel = null)
        show(state.copy(draft = draft))
        compose.onNodeWithText("An earlier job", substring = true).assertIsDisplayed()
        compose.onNodeWithTag("open-job").performClick()
        compose.runOnIdle { assertEquals(listOf("submit"), actions.calls) }
    }

    @Test
    fun reusedKeyOffersStartOverOnlyAfterTheJobBook() {
        show(IntakeSamples.details(SubmitState.KeyReused(reviewed = false)))
        compose.onNodeWithTag("key-reused-start-over").assertDoesNotExist()
        compose.onNodeWithTag("open-job").assertIsNotEnabled()
        compose.onNodeWithTag("key-reused-job-book").performClick()
        compose.runOnIdle { assertEquals(1, jobBook) }
    }

    @Test
    fun detailsOnlyOfferNext() {
        show(IntakeSamples.details(SubmitState.Idle))
        compose.onNodeWithTag("open-job").assertDoesNotExist()
        compose.onNodeWithTag("intake-next").assertTextContains("Next").performClick()
        compose.runOnIdle { assertEquals(listOf("next"), actions.calls) }
    }

    @Test
    fun estimateIsRequiredEvenWhenPhotosAreSkipped() {
        show(IntakeSamples.details(SubmitState.Idle).copy(step = IntakeStep.Estimate))
        compose.onNodeWithTag("rough-estimate").assertIsDisplayed()
        compose.onNodeWithTag("open-job").assertIsNotEnabled()
    }

    @Test
    fun estimateUsesTheFullFlatTabletWidth() {
        size = DpSize(960.dp, 840.dp)
        show(IntakeSamples.details(SubmitState.Idle).copy(step = IntakeStep.Estimate))
        val button = compose.onNodeWithTag("open-job").fetchSemanticsNode().boundsInRoot
        val window = compose.onRoot().fetchSemanticsNode().boundsInRoot
        assertTrue(button.width > window.width * 0.8f)
    }

    @Test
    fun bookPostureKeepsSearchBesideTheForm() {
        size = DpSize(840.dp, 700.dp)
        show(IntakeSamples.details(SubmitState.Idle), posture = Fold(DpRect(416.dp, 0.dp, 424.dp, 700.dp), vertical = true))
        compose.onNodeWithTag("customer-search").assertIsDisplayed()
        compose.onNodeWithTag("intake-details-pane").assertIsDisplayed()
        compose.onNodeWithTag("intake-next").assertIsDisplayed()
        compose.onNodeWithTag("change-vehicle").assertDoesNotExist()
    }

    @Test
    fun unfoldingKeepsTheSearchFieldFocused() {
        show(IntakeSamples.picking())
        val search = compose.onNode(hasTestTag("customer-search") and hasSetTextAction())
        search.performClick()
        search.assertIsFocused()
        size = DpSize(960.dp, 840.dp)
        compose.waitForIdle()
        compose.onNodeWithTag("intake-details-pane").assertIsDisplayed()
        compose.onNode(hasTestTag("customer-search") and hasSetTextAction()).assertIsFocused()
    }

    @Test
    fun openJobStaysReachableAtDoubleText() {
        fontScale = 2f
        show(IntakeSamples.details(SubmitState.Idle))
        compose.onNodeWithTag("intake-next").assertIsDisplayed()
        compose.onNodeWithContentDescription("KA 01 AB 1234").assertIsDisplayed()
    }

    @Test
    fun sharedPhoneSheetNeedsAnExplicitChoice() {
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewCustomer(matches = listOf(IntakeSamples.ravi, IntakeSamples.meena)))
        compose.onAllNodesWithTag("use-customer").assertCountEquals(2)
        compose.onNodeWithTag("create-anyway").performClick()
        compose.runOnIdle { assertTrue("createAnyway" in sheets.calls) }
    }

    @Test
    fun newCustomerAgreesToMessagesUntilStaffTurnItOff() {
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewCustomer())
        val switch = compose.onNodeWithTag("customer-messages")
        switch.performScrollTo().assertIsOn()
        switch.assertTextContains("Customer agrees to receive WhatsApp messages about their vehicle from Pai Motors")
        switch.performClick()
        compose.runOnIdle { assertEquals(listOf("changeCustomer"), sheets.calls) }
    }
}

package com.sankrav.garage

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsNotFocused
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsSelected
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
import com.sankrav.garage.core.customers.CustomerErrors
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.CustomerSheetHost
import com.sankrav.garage.core.customers.FuelType
import com.sankrav.garage.core.customers.NewCustomerContent
import com.sankrav.garage.core.customers.VehicleForm
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.DateActions
import com.sankrav.garage.core.ui.DateFieldText
import com.sankrav.garage.features.intake.IntakeForm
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
import java.time.LocalDate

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
        compose.onNodeWithTag("customer-search").assertIsDisplayed().assertIsNotFocused()
        compose.onNodeWithTag("intake-details-pane").assertIsDisplayed()
        compose.onNodeWithTag("intake-next").assertIsDisplayed()
        compose.onNodeWithTag("change-vehicle").assertDoesNotExist()
    }

    @Test
    fun customerSearchStartsFocusedAndStaysFocusedWhenUnfolding() {
        show(IntakeSamples.picking())
        val search = compose.onNode(hasTestTag("customer-search") and hasSetTextAction())
        search.assertIsFocused()
        size = DpSize(960.dp, 840.dp)
        compose.waitForIdle()
        compose.onNodeWithTag("intake-details-pane").assertIsDisplayed()
        compose.onNode(hasTestTag("customer-search") and hasSetTextAction()).assertIsFocused()
    }

    @Test
    fun newIntakeHasOneComplaintFieldAndPinnedNext() {
        show(IntakeSamples.details(SubmitState.Idle).copy(form = IntakeForm()))
        compose.onNodeWithTag("intake-RequestedWork").assertDoesNotExist()
        compose.onNodeWithTag("intake-Complaint").performScrollTo().assertIsDisplayed()
        compose.onNodeWithTag("intake-Belongings").performScrollTo().assertIsDisplayed()
        compose.onNodeWithTag("intake-ExistingDamage").performScrollTo().assertIsDisplayed()
        compose.onNodeWithTag("handover").performScrollTo().assertIsDisplayed()
        compose.onNodeWithTag("intake-next").assertIsDisplayed()
    }

    private fun openHandover(): LocalDate {
        val date = LocalDate.now().plusDays(3)
        show(IntakeSamples.details(SubmitState.Idle).copy(form = IntakeForm(handover = date)))
        compose.onNodeWithTag("handover").performScrollTo().performClick()
        return date
    }

    @Test
    fun handoverActionsAreSeparateAndCancelPreservesDate() {
        openHandover()
        assertSeparateActions(listOf("Clear", "Cancel", "Done"))
        compose.onNodeWithText("Cancel").performClick()
        compose.runOnIdle { assertTrue(actions.calls.isEmpty()) }
    }

    @Test
    fun doneConfirmsSelectedHandover() {
        val date = openHandover()
        compose.onNodeWithText("Done").performClick()
        compose.runOnIdle { assertEquals(listOf("handover:$date"), actions.calls) }
    }

    @Test
    fun clearRemovesSelectedHandover() {
        openHandover()
        compose.onNodeWithText("Clear").performClick()
        compose.runOnIdle { assertEquals(listOf("handover:null"), actions.calls) }
    }

    @Test
    fun longDateActionsWrapAtDoubleText() {
        fontScale = 2f
        size = DpSize(320.dp, 640.dp)
        val labels = listOf("മായ്ക്കുക", "റദ്ദാക്കുക", "പൂർത്തിയായി")
        val text = DateFieldText("Date", labels[2], labels[1], labels[0])
        compose.setGarageContent {
            Sized { GarageTheme { DateActions(text, {}, {}, {}) } }
        }
        assertSeparateActions(labels)
    }

    private fun assertSeparateActions(labels: List<String>) {
        val bounds =
            labels.map {
                compose
                    .onNodeWithText(it)
                    .assertIsDisplayed()
                    .fetchSemanticsNode()
                    .boundsInRoot
            }
        bounds.forEachIndexed { index, rect ->
            assertTrue(bounds.drop(index + 1).none { it.overlaps(rect) })
        }
    }

    @Test
    fun restoredIntakePreservesTheSeparateWorkNote() {
        show(IntakeSamples.details(SubmitState.Idle))
        compose.onNodeWithTag("intake-Complaint").assertTextContains("Brakes squeal at low speed")
        compose.onNodeWithTag("intake-RequestedWork").performScrollTo().assertTextContains("General service")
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
    fun newVehicleFuelChoicePreservesDetailsAndCloseDoesNotSave() {
        val form = VehicleForm("KA01AB1234", "Swift")
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewVehicle(IntakeSamples.ravi, form))
        compose.onNodeWithText("Petrol").assertIsSelected()
        compose.onNodeWithText("Electric").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(form.copy(fuelType = FuelType.Electric), sheets.lastVehicle) }
        compose.onNodeWithTag("close-new-vehicle").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf("changeVehicle", "dismiss"), sheets.calls) }
    }

    @Test
    fun newVehicleDisablesFuelSelectionDuringSave() {
        val form = VehicleForm(fuelType = FuelType.Hybrid)
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewVehicle(IntakeSamples.ravi, form, busy = true))
        compose.onNodeWithText("Hybrid").assertIsSelected().assertIsNotEnabled()
        compose.onNodeWithText("Diesel").assertIsNotEnabled()
    }

    @Test
    fun newCustomerStartsWithIndiaPrefixAndClosesWithoutSaving() {
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewCustomer())
        compose.onNodeWithTag("india-prefix", useUnmergedTree = true).assertIsDisplayed()
        val phone = compose.onNodeWithTag("customer-phone").fetchSemanticsNode().config
        assertEquals("Customer phone", phone[SemanticsProperties.HintText])
        assertEquals("", phone[SemanticsProperties.EditableText].text)
        compose.onNodeWithTag("close-new-customer").performClick()
        compose.runOnIdle { assertEquals(listOf("dismiss"), sheets.calls) }
    }

    @Test
    fun newCustomerPhoneExposesLabelValueAndErrorTogether() {
        val sheet =
            CustomerSheet.NewCustomer(
                form = CustomerForm(phone = "987"),
                errors = CustomerErrors(phone = TextValue.Literal("Incomplete number")),
            )
        show(IntakeSamples.picking(), sheet = sheet)
        val phone = compose.onNodeWithTag("customer-phone")
        phone.assertTextContains("Incomplete number")
        val config = phone.fetchSemanticsNode().config
        assertEquals("Customer phone", config[SemanticsProperties.HintText])
        assertEquals("987", config[SemanticsProperties.EditableText].text)
        assertEquals("Incomplete number", config[SemanticsProperties.Error])
        assertTrue(SemanticsProperties.ContentDescription !in config)
    }

    @Test
    fun newCustomerPhoneAndSaveStayReachableAtDoubleText() {
        // Modal windows use the device density. Exercise the full sheet content under the override.
        fontScale = 2f
        val form = CustomerForm(phone = "9876543210")
        compose.setGarageContent {
            Sized {
                GarageTheme {
                    Column(Modifier.verticalScroll(rememberScrollState())) {
                        NewCustomerContent(CustomerSheet.NewCustomer(form = form), sheets, "Pai Motors")
                    }
                }
            }
        }
        compose
            .onNodeWithTag("customer-phone")
            .performScrollTo()
            .assertIsDisplayed()
            .assertTextContains(form.phone)
        compose.onNodeWithTag("india-prefix", useUnmergedTree = true).assertDoesNotExist()
        compose
            .onNodeWithTag("save-customer")
            .performScrollTo()
            .assertIsDisplayed()
            .performClick()
        compose.runOnIdle { assertEquals(listOf("saveCustomer"), sheets.calls) }
    }

    @Test
    fun newCustomerSaveStaysReachableInModal() {
        val sheet = CustomerSheet.NewCustomer(form = CustomerForm(phone = "9876543210"))
        show(IntakeSamples.picking(), sheet = sheet)
        compose.onNodeWithTag("customer-phone").performScrollTo().assertTextContains("9876543210")
        compose.onNodeWithTag("customer-email").performScrollTo().assertIsDisplayed()
        compose
            .onNodeWithTag("save-customer")
            .performScrollTo()
            .assertIsDisplayed()
            .performClick()
        compose.runOnIdle { assertEquals(listOf("saveCustomer"), sheets.calls) }
    }

    @Test
    fun newCustomerAgreesToMessagesUntilStaffTurnItOff() {
        show(IntakeSamples.picking(), sheet = CustomerSheet.NewCustomer())
        val switch = compose.onNodeWithTag("customer-messages")
        switch.performScrollTo().assertIsOn()
        switch.assertTextContains("WhatsApp vehicle updates from Pai Motors")
        switch.assertTextContains("Ask first. Turn off if declined.")
        switch.performClick()
        compose.runOnIdle { assertEquals(listOf("changeCustomer"), sheets.calls) }
    }
}

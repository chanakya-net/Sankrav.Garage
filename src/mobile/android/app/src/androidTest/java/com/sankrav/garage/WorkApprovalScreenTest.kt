package com.sankrav.garage

import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.then
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobWorkDto
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.features.work.AnswerForm
import com.sankrav.garage.features.work.EntryForm
import com.sankrav.garage.features.work.ItemForm
import com.sankrav.garage.features.work.WorkLine
import com.sankrav.garage.features.work.WorkTotals
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.resolveLayout
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

internal class WorkApprovalScreenTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private var hinge by mutableStateOf<Fold?>(null)
    private var language by mutableStateOf("en-IN")
    private var scale by mutableFloatStateOf(1f)
    private val model = testFeatures().tabs.work
    private val rules = WorkRules(garageJson.decodeFromString<JobWorkDto>(WORK), testWorkspace())

    @Test
    fun correctionPrefillsTotalAndAcceptsEitherDirectionWithoutNote() {
        val original = rules.work.lines.single()
        val line = original.copy(status = "Covered", usedQuantity = "2")
        val recorded = WorkRules(rules.work.copy(lines = listOf(line)), testWorkspace())
        model.edit(EntryDraft.correction(line))
        compose.setGarageContent {
            GarageTheme(Appearance()) {
                GarageSheet(onDismiss = {}) {
                    EntryForm(model.state.draft as EntryDraft, recorded, model)
                }
            }
        }
        val quantity = compose.onNodeWithTag("usage-quantity")
        quantity.assertTextContains("2")
        quantity.performTextReplacement("1.5")
        compose.runOnIdle {
            val draft = model.state.draft as EntryDraft
            assertEquals("-0.5", draft.amount.toString())
            assertEquals(true, draft.valid(line))
        }
        quantity.performTextReplacement("2.5")
        compose.runOnIdle { assertEquals("0.5", (model.state.draft as EntryDraft).amount.toString()) }
        compose.onNodeWithTag("usage-toggle-note").performClick()
        quantity.assertTextContains("2.5")
    }

    @Test
    fun usageStartsAtPlannedQuantityAndKeepsEditsWhenTogglingNotes() {
        model.edit(EntryDraft.usage(rules.work.lines.single()))
        compose.setGarageContent {
            GarageTheme(Appearance()) {
                GarageSheet(onDismiss = {}) {
                    EntryForm(model.state.draft as EntryDraft, rules, model)
                }
            }
        }
        val quantity = compose.onNodeWithTag("usage-quantity")
        quantity.assertTextContains("2")
        quantity.performTextReplacement("1.5")
        val toggle = compose.onNodeWithTag("usage-toggle-note")
        toggle.performClick()
        toggle.performClick()
        quantity.assertTextContains("1.5")
        compose.runOnIdle { assertEquals(false, (model.state.draft as EntryDraft).suggested) }
    }

    @Test
    fun pendingLineOnlyOffersEditAndRemove() {
        compose.setGarageContent {
            GarageTheme(Appearance()) { WorkLine(rules.work.lines.single(), rules, model) }
        }
        compose.onNodeWithText("Record used").assertDoesNotExist()
        compose.onNodeWithText("Correction").assertDoesNotExist()
        compose.onNodeWithText("Edit").assertIsDisplayed()
        compose.onNodeWithText("Remove").assertIsDisplayed()
    }

    @Test
    fun approvedLineOnlyOffersCorrectionAfterUsage() {
        val original = rules.work.lines.single()
        var used by mutableStateOf("0")
        compose.setGarageContent {
            GarageTheme(Appearance()) { WorkLine(original.copy(status = "Covered", usedQuantity = used), rules, model) }
        }
        compose.onNodeWithText("Record used").assertIsDisplayed()
        compose.onNodeWithText("Correction").assertDoesNotExist()
        compose.runOnIdle { used = "0.5" }
        compose.onNodeWithText("Correction").assertIsDisplayed()
    }

    @Test
    fun declinedWorkOnlyAllowsReversingExistingUsageInDetails() {
        val original = rules.work.lines.single()
        val line = original.copy(status = "Declined")
        var used by mutableStateOf("0")
        compose.setGarageContent {
            GarageTheme(Appearance()) { WorkLine(line.copy(usedQuantity = used), rules, model) }
        }
        compose.onNodeWithTag("line-details-" + line.id).performClick()
        listOf("Record used", "Edit", "Correction", "Remove").forEach {
            compose.onNodeWithText(it).assertDoesNotExist()
        }
        compose.runOnIdle { used = "1" }
        compose.onNodeWithText("Correction").assertIsDisplayed()
        listOf("Record used", "Edit", "Remove").forEach { compose.onNodeWithText(it).assertDoesNotExist() }
    }

    @Test
    fun workLineShowsTotalOnceAndExpandsNotes() {
        val original = rules.work.lines.single()
        val line = original.copy(unitPricePaise = 15000, plannedTotalPaise = 30000)
        compose.setGarageContent {
            GarageTheme(Appearance()) { WorkLine(line, rules, model) }
        }
        compose.onNodeWithText("₹300", useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithText("₹150", substring = true).assertDoesNotExist()
        val note = compose.onNodeWithText("Oil is dirty", substring = true)
        val proposer = compose.onNodeWithText("Proposed by", substring = true)
        note.assertDoesNotExist()
        proposer.assertDoesNotExist()
        compose.onNodeWithTag("line-details-" + line.id).performClick()
        proposer.assertIsDisplayed()
        note.assertIsDisplayed()
        compose.onNodeWithTag("line-details-" + line.id).performClick()
        note.assertDoesNotExist()
    }

    @Test
    fun totalPriceAndOptionalNotesSurviveExpansion() {
        model.edit(ItemEditor())
        compose.setGarageContent {
            GarageTheme(Appearance()) {
                GarageSheet(onDismiss = {}) {
                    ItemForm(model.state.draft as ItemEditor, rules, model)
                }
            }
        }
        compose.onNodeWithTag("line-name").performTextReplacement("Oil filter")
        compose.onNodeWithTag("line-quantity").performTextReplacement("2")
        compose.onNodeWithTag("line-total").performTextReplacement("750")
        compose.onNodeWithTag("line-notes").performClick()
        compose.onNodeWithTag("line-notes").performClick()
        compose.runOnIdle {
            val item = (model.state.draft as ItemEditor).item
            assertEquals(37500L, item.paise)
            assertEquals(true, item.valid(false, true))
        }
    }

    @Test
    fun approvedAmountOpensHistoryOnlyWhenAvailable() {
        var available by mutableStateOf(false)
        var opens = 0
        compose.setGarageContent {
            GarageTheme(Appearance()) {
                WorkTotals(rules, showNotice = false, openHistory = if (available) ({ opens++ }) else null)
            }
        }
        val history = compose.onNodeWithTag("approval-history")
        history.assertDoesNotExist()
        compose.runOnIdle { available = true }
        history.assertIsDisplayed().performClick()
        compose.runOnIdle { assertEquals(1, opens) }
    }

    @Test
    fun recordingDecisionsKeepsNotesWithTheirItems() {
        val part = rules.work.lines.single()
        val labour = part.copy(id = "labour", description = "Service", kind = "Labour")
        val estimate = rules.work.estimates.single()
        val work =
            rules.work.copy(
                lines = listOf(part, labour),
                estimates = listOf(estimate.copy(needsApprovalCount = 2, approvalLineIds = listOf(part.id, labour.id))),
            )
        val twoItems = WorkRules(work, testWorkspace())
        model.edit(AnswerDraft("estimate", name = "Anu"))
        compose.setGarageContent {
            GarageTheme(Appearance()) {
                GarageSheet(onDismiss = {}) {
                    AnswerForm(model.state.draft as AnswerDraft, twoItems, model::edit, true, {}) { error("Unexpected save") }
                }
            }
        }
        compose.onNodeWithTag("method-InPerson").performClick()
        compose.onNodeWithTag("decision-part-Approved").performClick()
        compose.onNodeWithTag("work-submit").assertIsNotEnabled()
        compose.onNodeWithTag("decision-labour-Declined").performClick()
        val toggle = compose.onNodeWithTag("approval-note-toggle-labour")
        val note = compose.onNodeWithTag("approval-note-labour")
        note.assertDoesNotExist()
        toggle.performClick()
        note.performTextReplacement("Next visit")
        toggle.performClick()
        note.assertDoesNotExist()
        compose.onNodeWithTag("work-submit").assertIsEnabled()
        compose.runOnIdle {
            val draft = model.state.draft as AnswerDraft
            assertEquals("InPerson", draft.method)
            assertEquals(mapOf("part" to "Approved", "labour" to "Declined"), draft.choices)
            assertEquals(mapOf("labour" to "Next visit"), draft.notes)
        }
    }

    @Test
    fun phoneDecisionSurvivesFoldLocaleAndTextScaleWithoutSubmitting() {
        var saves = 0
        model.edit(AnswerDraft("estimate", choices = mapOf("part" to "Declined")))
        compose.setGarageContent {
            val size = if (hinge == null) DpSize(360.dp, 800.dp) else DpSize(960.dp, 840.dp)
            val config =
                DeviceConfigurationOverride.ForcedSize(size) then
                    DeviceConfigurationOverride.Locales(LocaleList(language)) then DeviceConfigurationOverride.FontScale(scale)
            DeviceConfigurationOverride(config) {
                GarageTheme(Appearance()) {
                    CompositionLocalProvider(LocalAdaptiveLayout provides resolveLayout(size, hinge, scale)) {
                        GarageSheet(onDismiss = {}) {
                            AnswerForm(model.state.draft as AnswerDraft, rules, model::edit, enabled = true, cancel = {}) { saves++ }
                        }
                    }
                }
            }
        }
        compose.onNodeWithTag("approval-name").performTextReplacement("Anu")
        compose.runOnIdle { hinge = Fold(DpRect(465.dp, 0.dp, 495.dp, 840.dp), vertical = true) }
        compose.onNodeWithTag("approval-name").assertTextContains("Anu")
        compose.runOnIdle {
            hinge = Fold(DpRect(0.dp, 405.dp, 960.dp, 435.dp), vertical = false)
            language = "kn-IN"
        }
        compose.onNodeWithTag("approval-name").assertTextContains("Anu")
        compose.runOnIdle {
            hinge = null
            scale = 2f
        }
        compose.onNodeWithTag("approval-name").assertTextContains("Anu")
        assertEquals("Declined", (model.state.draft as AnswerDraft).choices["part"])
        assertEquals(0, saves)
        compose
            .onNodeWithTag("work-submit")
            .performScrollTo()
            .assertIsEnabled()
            .performClick()
        compose.runOnIdle { assertEquals(1, saves) }
    }

    private companion object {
        const val WORK =
            """
            {"jobId":"job","jobNumber":"J1","workStatus":"Open","revision":1,"timeZone":"Asia/Kolkata",
             "approvalState":"WaitingForApproval","customerHasEmail":false,"customerPhoneUsable":true,
             "permissions":{"canEditLines":true,"canSeePrices":true,"canSetPrices":true,"canSendForApproval":true,
                 "canRecordApproval":true,"canCompleteAndDeliver":true,"canEditCustomer":true},
             "lines":[{"id":"part","kind":"Part","description":"Oil","unit":"L","plannedQuantity":"2",
                 "reasonNeeded":"Oil is dirty","impactIfNotDone":"Engine wear","isPriced":true,"usedQuantity":"0",
                 "status":"NeedsApproval","need":"NewLine","attention":"None","proposedBy":"a","proposedByName":"A",
                 "entries":[],"updatedAt":"2026-10-01T00:00:00Z"}],
             "estimates":[{"documentId":"estimate","version":1,"needsApprovalCount":1,"createdByName":"A",
                 "createdAt":"2026-10-01T00:10:00Z","approvalLineIds":["part"]}],
             "requests":[],"approvals":[],"handover":{}}
            """
    }
}

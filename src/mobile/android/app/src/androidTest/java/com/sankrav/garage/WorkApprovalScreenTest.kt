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
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.onNodeWithTag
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
import com.sankrav.garage.core.work.JobWorkDto
import com.sankrav.garage.core.work.WorkRules
import com.sankrav.garage.features.work.AnswerForm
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
                            AnswerForm(model.state.draft as AnswerDraft, rules, model::edit, enabled = true) { saves++ }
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

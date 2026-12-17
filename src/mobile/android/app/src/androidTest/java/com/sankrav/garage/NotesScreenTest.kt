package com.sankrav.garage

import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.then
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.notes.NotesTab
import com.sankrav.garage.features.notes.QueueStrip
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test

internal class NotesScreenTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val tabs = testFeatures().tabs
    private val ws = testWorkspace()
    private val job = garageJson.decodeFromString<JobDetailDto>(shownDetail("Delivered", ""))
    private val row =
        OutboxItem("id", ws.scope.ownerKey, ws.memberId, job.id, OutboxType.NOTE, OutboxState.WAITING, 1L, noteBody = "Queued")
    private var size by mutableStateOf(DpSize(360.dp, 800.dp))
    private var locale by mutableStateOf("en-IN")
    private var scale by mutableFloatStateOf(1f)

    @Test
    fun closedJobCanReceiveNotesAndKeepsInputAcrossSizeAndLanguageChanges() {
        compose.setGarageContent {
            val config =
                DeviceConfigurationOverride.ForcedSize(size) then
                    DeviceConfigurationOverride.Locales(LocaleList(locale)) then DeviceConfigurationOverride.FontScale(scale)
            DeviceConfigurationOverride(config) {
                GarageTheme(Appearance()) { key(size) { NotesTab(tabs.notes, ws, job, listOf(row)) } }
            }
        }
        compose.onNodeWithText("Queued").assertIsDisplayed()
        compose.onNodeWithTag("add-note").assertIsNotEnabled()
        compose.onNodeWithTag("note-body").performTextReplacement("Ready for pickup")
        compose.runOnIdle {
            size = DpSize(930.dp, 780.dp)
            locale = "kn-IN"
            scale = 2f
        }
        compose.onNodeWithTag("note-body").assertIsFocused().assertTextContains("Ready for pickup")
        compose.onNodeWithTag("add-note").assertIsEnabled()
        compose.runOnIdle { tabs.reset() }
        compose.onNodeWithTag("add-note").assertIsNotEnabled()
    }

    @Test
    fun blockedAndReplacementMembershipRowsNeverRevealText() {
        val hidden = listOf(row.copy(state = OutboxState.BLOCKED), row.copy(id = "new", memberId = "other"))
        compose.setGarageContent {
            GarageTheme(Appearance()) { NotesTab(tabs.notes, ws, job, hidden) }
        }
        compose.onNodeWithText("Queued").assertDoesNotExist()
        compose.onNodeWithTag("note-body").performTextReplacement("a".repeat(4_001))
        compose.onNodeWithTag("add-note").assertIsNotEnabled()
    }

    @Test
    fun waitingNoteOnlyOffersRetryAfterFailureAndHonoursOnlyTheServerDeadline() {
        var item by mutableStateOf(row)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.Locales(LocaleList("en-IN"))) {
                GarageTheme(Appearance()) { NotesTab(tabs.notes, ws, job, listOf(item)) }
            }
        }
        compose.onNodeWithText("Try again").assertDoesNotExist()
        compose.onNodeWithText("Delete from phone").assertDoesNotExist()
        val later = System.currentTimeMillis() + 600_000L
        compose.runOnIdle { item = row.copy(attemptCount = 4, nextRetryAtEpochMs = later) }
        compose.onNodeWithText("Try again").assertIsEnabled()
        compose.runOnIdle { item = item.copy(serverRetryAtEpochMs = later) }
        compose.onNodeWithText("Try again").assertIsNotEnabled()
        compose.onNodeWithText("Delete from phone").performClick()
        compose.onNodeWithText("Only the copy on this phone will be deleted.").assertIsDisplayed()
    }

    @Test
    fun completionKeepsEvidenceVisibleButStopsNewNotesAndRetriesUntilReopened() {
        var status by mutableStateOf(JobWorkStatus.InProgress)
        val failed = row.copy(state = OutboxState.FAILED)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.Locales(LocaleList("en-IN"))) {
                GarageTheme(Appearance()) { NotesTab(tabs.notes, ws, job.copy(workStatus = status), listOf(failed)) }
            }
        }
        compose.onNodeWithTag("note-body").performTextReplacement("Ready for handover")
        compose.runOnIdle { status = JobWorkStatus.WorkComplete }
        compose.onNodeWithTag("note-body").assertDoesNotExist()
        compose.onNodeWithTag("add-note").assertDoesNotExist()
        compose.onNodeWithText("Try again").assertDoesNotExist()
        compose.onNodeWithText("Queued").assertIsDisplayed()
        compose.runOnIdle {
            tabs.notes.add(ws, job.id)
            assertFalse(tabs.notes.submitting)
            status = JobWorkStatus.InProgress
        }
        compose.onNodeWithTag("add-note").assertIsEnabled()
        compose.onNodeWithText("Try again").assertIsEnabled()
    }

    @Test
    fun emptyWorkshopQueueClosesTheSheetAndStaysClosedForNewItems() {
        var rows by mutableStateOf(listOf(row))
        compose.setGarageContent {
            GarageTheme(Appearance()) { QueueStrip(tabs.notes, ws, rows, false) {} }
        }
        compose.onNodeWithTag("outbox-strip").performClick()
        compose.runOnIdle { rows = emptyList() }
        compose.onNodeWithTag("outbox-strip").assertDoesNotExist()
        compose.runOnIdle {
            assertFalse(tabs.notes.sheet)
            rows = listOf(row)
        }
        compose.onNodeWithTag("outbox-strip").assertIsDisplayed()
        compose.runOnIdle { assertFalse(tabs.notes.sheet) }
    }
}

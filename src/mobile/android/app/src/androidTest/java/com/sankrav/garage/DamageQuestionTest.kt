package com.sankrav.garage

import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Rect
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.Text
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isEnabled
import androidx.compose.ui.test.junit4.StateRestorationTester
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.core.graphics.createBitmap
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.damage.DamageOval
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.photos.Checking
import com.sankrav.garage.features.photos.Cut
import com.sankrav.garage.features.photos.DamageQuestion
import com.sankrav.garage.features.photos.WaitingPhoto
import com.sankrav.garage.features.photos.closeUpArea
import com.sankrav.garage.theme.GarageTheme
import kotlinx.coroutines.CompletableDeferred
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import java.io.File
import java.util.UUID

class DamageQuestionTest {
    @get:Rule
    val compose = createComposeRule()

    private val photo = File(InstrumentationRegistry.getInstrumentation().targetContext.cacheDir, UUID.randomUUID().toString())
    private val left = DamageOval(.2f, .3f, .05f, .03f, 20f)
    private val right = DamageOval(.8f, .7f, .1f, .1f, 0f)
    private var answered: List<DamageOval>? = null

    @Before
    fun draw() {
        val picture = createBitmap(600, 800).apply { eraseColor(Color.LTGRAY) }
        photo.outputStream().use { picture.compress(Bitmap.CompressFormat.JPEG, 90, it) }
    }

    @After
    fun remove() {
        photo.delete()
    }

    @Test
    fun onlyTheMarksAnsweredWithYesAreKept() {
        compose.setContent { GarageTheme { DamageQuestion(photo, listOf(left, right)) { answered = it } } }
        compose.onNodeWithText("1 of 2").assertExists()
        compose.waitUntil(5_000) { enabled("damage-no") }
        compose.onNodeWithTag("damage-no").performScrollTo().performClick()
        compose.onNodeWithText("2 of 2").assertExists()
        assertEquals(null, answered)
        compose.waitUntil(5_000) { enabled("damage-yes") }
        compose.onNodeWithTag("damage-yes").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf(right), answered) }
    }

    @Test
    fun turningThePhoneBetweenTwoMarksKeepsTheFirstAnswer() {
        val phone = StateRestorationTester(compose)
        phone.setContent { GarageTheme { DamageQuestion(photo, listOf(left, right)) { answered = it } } }
        compose.waitUntil(5_000) { enabled("damage-yes") }
        compose.onNodeWithTag("damage-yes").performScrollTo().performClick()
        compose.onNodeWithText("2 of 2").assertExists()
        phone.emulateSavedInstanceStateRestore()
        compose.onNodeWithText("2 of 2").assertExists()
        compose.waitUntil(5_000) { enabled("damage-no") }
        compose.onNodeWithTag("damage-no").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf(left), answered) }
    }

    @Test
    fun nothingCanBeAnsweredBeforeItsOwnPictureShows() {
        val gates = List(2) { CompletableDeferred<Cut?>() }
        val marks = listOf(left, right)
        compose.setContent {
            GarageTheme { DamageQuestion(photo, marks, load = { _, mark -> gates[marks.indexOf(mark)].await() }) { answered = it } }
        }
        compose.onNodeWithTag("damage-yes").performScrollTo().assertIsNotEnabled()
        gates[0].complete(Cut(createBitmap(10, 10), Rect(0, 0, 240, 240), 600, 800))
        compose.waitUntil { enabled("damage-yes") }
        compose.onNodeWithTag("damage-yes").performClick()
        compose.onNodeWithTag("damage-yes").performScrollTo().assertIsNotEnabled()
        compose.onNodeWithTag("damage-no").assertIsNotEnabled()
        // The second picture can't be read, so there is nothing to confirm.
        gates[1].complete(null)
        compose.waitUntil { enabled("damage-no") }
        compose.onNodeWithTag("damage-yes").assertIsNotEnabled()
        compose.onNodeWithTag("damage-no").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf(left), answered) }
    }

    @Test
    fun theQuestionGoesAwayWhenTheWaitEndsAndNothingElseChanges() {
        val until = System.currentTimeMillis() + 2_500
        val row =
            OutboxItem("a", "owner", "member", "job", OutboxType.PHOTO, OutboxState.WAITING, 0, nextRetryAtEpochMs = until)
        compose.setContent { GarageTheme { WaitingPhoto(listOf(row)) { Text("waiting " + it.id) } } }
        compose.onNodeWithText("waiting a").assertExists()
        compose.waitUntil(10_000) { compose.onAllNodesWithText("waiting a").fetchSemanticsNodes().isEmpty() }
        assertTrue(System.currentTimeMillis() >= until)
    }

    @Test
    fun onlyAPhotoOfTheOpenJobShowsThatItIsChecked() {
        val row = OutboxItem("a", "owner", "member", "job", OutboxType.PHOTO, OutboxState.WAITING, 0)
        var checked by mutableStateOf(setOf("photo of another job"))
        compose.setContent { GarageTheme { Column { Checking(listOf(row), checked) } } }
        val text = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.damage_checking)
        compose.onNodeWithText(text).assertDoesNotExist()
        checked = checked + row.id
        compose.onNodeWithText(text).assertExists()
    }

    private fun enabled(tag: String) = compose.onAllNodes(hasTestTag(tag) and isEnabled()).fetchSemanticsNodes().isNotEmpty()

    @Test
    fun theCloseUpStaysInsideThePhotoAndShowsTheWholeMark() {
        for (mark in listOf(left, right, DamageOval(.02f, .99f, .02f, .02f, 0f))) {
            val area = closeUpArea(mark, 600, 800)
            assertInside(area, 600, 800)
            assertEquals(area.width(), area.height())
            assertTrue(area.contains((mark.x * 600).toInt(), (mark.y * 800).toInt()))
        }
        // Larger than any square in the photo, lying, turned and standing.
        val wide = closeUpArea(DamageOval(.5f, .5f, .4f, .1f, 0f), 1600, 900)
        assertInside(wide, 1600, 900)
        assertTrue(wide.contains(Rect(160, 290, 1440, 610)))
        assertEquals(wide, closeUpArea(DamageOval(.5f, .5f, .1f, .4f, -90f), 1600, 900))
        val tall = closeUpArea(DamageOval(.5f, .5f, .2f, .7f, 0f), 900, 1600)
        assertInside(tall, 900, 1600)
        assertTrue(tall.contains(Rect(270, 170, 630, 1430)))
    }

    private fun assertInside(
        area: Rect,
        width: Int,
        height: Int,
    ) = assertTrue(Rect(0, 0, width, height).contains(area))
}

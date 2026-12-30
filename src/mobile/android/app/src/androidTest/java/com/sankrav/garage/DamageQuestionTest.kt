package com.sankrav.garage

import android.graphics.Bitmap
import android.graphics.Color
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.damage.DamageOval
import com.sankrav.garage.features.photos.DamageQuestion
import com.sankrav.garage.features.photos.closeUpArea
import com.sankrav.garage.theme.GarageTheme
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
        val picture = Bitmap.createBitmap(600, 800, Bitmap.Config.ARGB_8888).apply { eraseColor(Color.LTGRAY) }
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
        compose.onNodeWithTag("damage-no").performScrollTo().performClick()
        compose.onNodeWithText("2 of 2").assertExists()
        assertEquals(null, answered)
        compose.onNodeWithTag("damage-yes").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf(right), answered) }
    }

    @Test
    fun theCloseUpStaysInsideThePhotoAndShowsTheWholeMark() {
        for (mark in listOf(left, right, DamageOval(.02f, .99f, .4f, .2f, 0f))) {
            val area = closeUpArea(mark, 600, 800)
            assertTrue(area.left >= 0 && area.top >= 0 && area.right <= 600 && area.bottom <= 800)
            assertEquals(area.width(), area.height())
            assertTrue(area.contains((mark.x * 600).toInt(), (mark.y * 800).toInt()))
        }
    }
}

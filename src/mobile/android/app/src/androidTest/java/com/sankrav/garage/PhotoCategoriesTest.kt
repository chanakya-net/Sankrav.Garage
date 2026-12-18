package com.sankrav.garage

import android.graphics.Bitmap
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.photos.Gallery
import com.sankrav.garage.features.photos.Kind
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.File

internal class PhotoCategoriesTest {
    @get:Rule
    val compose = createGarageComposeRule()
    private val photos = testFeatures().tabs.photos
    private val ws = testWorkspace()
    private var appearance by mutableStateOf(Appearance(mode = Brightness.Light))
    private var size by mutableStateOf(DpSize(390.dp, 800.dp))
    private var large by mutableStateOf(false)
    private val pending =
        OutboxItem(
            "a",
            ws.scope.ownerKey,
            ws.memberId,
            SHOWN_JOB,
            OutboxType.PHOTO,
            OutboxState.WAITING,
            1L,
            photoKind = "Damage",
        )
    private var picks = 0

    private fun render(
        locked: Boolean = false,
        items: List<OutboxItem> = listOf(pending),
    ) {
        photos.bind(ws, SHOWN_JOB, locked)
        val task = checkNotNull(photos.task)
        compose.setGarageContent {
            val config =
                DeviceConfigurationOverride.ForcedSize(size) then
                    DeviceConfigurationOverride.FontScale(if (large) 2f else 1f) then
                    DeviceConfigurationOverride.Locales(LocaleList("en-IN"))
            DeviceConfigurationOverride(config) {
                GarageTheme(appearance) {
                    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                        Gallery(task, items, { picks++ }, {}, "Asia/Kolkata")
                    }
                }
            }
        }
    }

    @Test
    fun emptyGalleryHasNoCategoryClutter() {
        render(items = emptyList())
        compose.onNodeWithTag("photo-filter").assertDoesNotExist()
        compose.onNodeWithText("No photos yet.").assertIsDisplayed()
        compose.onNodeWithTag("photo-camera").assertIsDisplayed()
        compose.onNodeWithTag("photo-picker").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun filterPrecedesPendingPhotosAndActionsStayBelow() {
        render()
        compose.onNodeWithTag("category-Damage").assertDoesNotExist()
        val top =
            compose
                .onNodeWithTag("photo-filter")
                .fetchSemanticsNode()
                .boundsInRoot.bottom
        val tile = compose.onNodeWithText("Waiting").fetchSemanticsNode().boundsInRoot
        assertTrue(tile.top >= top)
        assertTrue(
            compose
                .onNodeWithTag("photo-camera")
                .fetchSemanticsNode()
                .boundsInRoot.top >= tile.bottom,
        )
        compose.onNodeWithTag("photo-filter").performClick()
        compose.onNodeWithTag("category-Damage").performScrollTo().performClick()
        compose.onNodeWithText("Waiting").assertIsDisplayed()
        shot("damage")
        compose.onNodeWithTag("photo-filter").performClick()
        compose.onNodeWithTag("category-FuelGauge").performScrollTo().performClick()
        compose.onNodeWithText("Waiting").assertDoesNotExist()
        compose.onNodeWithText("No photos in Fuel gauge yet.").assertIsDisplayed()
        compose.onNodeWithTag("photo-picker").performClick()
        assertEquals(1, picks)
        compose.runOnIdle { appearance = Appearance(mode = Brightness.Dark) }
        shot("empty-dark")
        compose.runOnIdle {
            large = true
            size = DpSize(320.dp, 800.dp)
        }
        compose.onNodeWithTag("photo-filter").performClick()
        compose
            .onNodeWithTag("category-Other")
            .performScrollTo()
            .assertIsDisplayed()
            .performClick()
        shot("large")
        compose.runOnIdle { size = DpSize(800.dp, 780.dp) }
        compose.onNodeWithTag("photo-camera").assertIsDisplayed().performClick()
        compose.runOnIdle {
            assertEquals(Kind.Other, photos.task?.capture?.filter)
            assertTrue(photos.task?.capture?.camera == true)
            photos.reset()
        }
    }

    @Test
    fun completedJobAllowsFilteringButNoNewPhotos() {
        render(locked = true)
        compose.onNodeWithTag("photo-filter").performClick()
        compose.onNodeWithTag("category-Damage").performScrollTo().performClick()
        compose.onNodeWithText("Waiting").assertIsDisplayed()
        compose.onNodeWithTag("photo-camera").assertDoesNotExist()
        compose.onNodeWithTag("photo-picker").assertDoesNotExist()
        compose.onNodeWithText("Guided intake photos").assertDoesNotExist()
        compose.runOnIdle { photos.reset() }
    }

    private fun shot(name: String) {
        val bitmap = compose.onRoot().captureToImage().asAndroidBitmap()
        val directory = InstrumentationRegistry.getInstrumentation().targetContext.filesDir
        File(directory, "photos-$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }
}

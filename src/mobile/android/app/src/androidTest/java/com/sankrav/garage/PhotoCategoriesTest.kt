package com.sankrav.garage

import android.content.ContextWrapper
import android.content.Intent
import android.graphics.Bitmap
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertContentDescriptionEquals
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.click
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.test.swipeRight
import androidx.compose.ui.test.then
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.features.photos.Gallery
import com.sankrav.garage.features.photos.GalleryContent
import com.sankrav.garage.features.photos.IntakeGallery
import com.sankrav.garage.features.photos.Kind
import com.sankrav.garage.features.photos.PhotoGallery
import com.sankrav.garage.features.photos.Prompt
import com.sankrav.garage.features.photos.RemovalConfirmation
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.File
import java.time.Instant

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
    fun importErrorSitsAboveGuidedCard() {
        photos.bind(ws, "intake:request:vehicle")
        val task = requireNotNull(photos.task)
        task.capture.pickerUnavailable()
        compose.setGarageContent { GarageTheme { IntakeGallery(task, emptyList(), {}, {}, {}) } }
        val error =
            compose
                .onNodeWithText("A photo could not be read. Take it again.")
                .fetchSemanticsNode()
                .boundsInRoot
        val card =
            compose
                .onNodeWithTag("guided-card")
                .fetchSemanticsNode()
                .boundsInRoot
        assertTrue(error.bottom <= card.top)
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun emptyGalleryHasNoCategoryClutter() {
        render(items = emptyList())
        compose.onNodeWithTag("photo-filter").assertDoesNotExist()
        compose.onNodeWithText("No photos yet.").assertDoesNotExist()
        compose.onNodeWithText("0/7 completed").assertIsDisplayed()
        val other = compose.onNodeWithTag("photo-add-Other").assertIsDisplayed().fetchSemanticsNode()
        val camera = compose.onNodeWithTag("photo-camera").fetchSemanticsNode()
        assertTrue(other.boundsInRoot.bottom <= camera.boundsInRoot.top)
        compose.onNodeWithText("Add photo").assertDoesNotExist()
        compose.onNodeWithText("0/4").assertIsDisplayed()
        compose.onNodeWithTag("photo-camera").assertIsDisplayed()
        compose.onNodeWithTag("photo-picker").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun jobUsesIntakeCardsWithPendingPhotosAndScopedCapture() {
        render()
        compose.onNodeWithTag("photo-filter").assertDoesNotExist()
        compose.onNodeWithTag("photos-next").assertDoesNotExist()
        val guide = compose.onNodeWithTag("guided-card").fetchSemanticsNode()
        val tile = compose.onNodeWithText("Waiting").fetchSemanticsNode()
        assertTrue(tile.boundsInRoot.top >= guide.boundsInRoot.bottom)
        compose.onNodeWithTag("photo-add-FuelGauge").performScrollTo().performClick()
        compose.onAllNodesWithText("Gallery")[1].performClick()
        compose.runOnIdle {
            assertEquals(1, picks)
            assertEquals(Kind.FuelGauge, photos.task?.capture?.filter)
            appearance = Appearance(mode = Brightness.Dark)
            large = true
            size = DpSize(320.dp, 800.dp)
        }
        compose.onNodeWithTag("intake-photo-grid").performScrollToNode(hasTestTag("photo-add-Other"))
        compose.onNodeWithTag("photo-add-Other").assertIsDisplayed()
        shot("large")
        compose.runOnIdle {
            large = false
            size = DpSize(800.dp, 780.dp)
        }
        compose.onNodeWithTag("photo-camera").assertIsDisplayed().performClick()
        compose.runOnIdle {
            assertEquals(Kind.All, photos.task?.capture?.filter)
            assertTrue(photos.task?.capture?.camera == true)
            photos.reset()
        }
    }

    @Test
    fun completedJobHasNoCaptureOrEmptyAddCards() {
        render(locked = true)
        compose.onNodeWithText("Waiting").assertIsDisplayed()
        compose.onNodeWithTag("photo-camera").assertDoesNotExist()
        compose.onNodeWithTag("photo-picker").assertDoesNotExist()
        compose.onNodeWithTag("photo-add-Damage").assertDoesNotExist()
        compose.onNodeWithText("Guided intake photos").assertDoesNotExist()
        compose.runOnIdle { photos.reset() }
    }

    private fun savedOutside() =
        JobPhotoDto(
            "front",
            SHOWN_JOB,
            "Outside",
            100,
            100,
            128,
            Instant.EPOCH,
            "Device",
            locationSource = "None",
            uploadedAt = Instant.EPOCH,
            phoneClockLooksWrong = false,
            memberId = "staff",
            takenByName = "Staff",
            viewUrl = "",
            previewUrl = "",
            linksExpireAt = Instant.EPOCH.plusSeconds(60),
        )

    @Test
    fun mixedJobRowMatchesHeightsAndShrinksWhenEmptied() {
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        var saved by mutableStateOf(listOf(savedOutside().copy(kind = "Damage")))
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(size)) {
                GarageTheme {
                    PhotoGallery(task, GalleryContent.job(saved, emptyList(), "Asia/Kolkata"), {}, {}, null)
                }
            }
        }
        val inside = compose.onNodeWithTag("photo-add-Inside")
        val damage = compose.onNodeWithTag("photo-add-Damage")
        damage.performScrollTo()
        val fullHeight = damage.fetchSemanticsNode().size.height
        assertEquals(fullHeight, inside.fetchSemanticsNode().size.height)
        compose.runOnIdle { saved = emptyList() }
        val compactHeight = damage.fetchSemanticsNode().size.height
        assertTrue(compactHeight < fullHeight)
        assertEquals(compactHeight, inside.fetchSemanticsNode().size.height)
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun insideKeepsItsSelectedPhotoWhenColumnsChange() {
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        val first = savedOutside().copy(kind = "Inside")
        val content = GalleryContent.job(listOf(first, first.copy(id = "second")), emptyList(), "Asia/Kolkata")
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(size)) {
                GarageTheme { PhotoGallery(task, content, {}, {}, null) }
            }
        }
        compose.onNodeWithTag("photo-add-Inside").performScrollTo()
        compose.onNodeWithTag("photo-add-Inside").performTouchInput {
            swipe(Offset(width * 0.85f, height * 0.25f), Offset(width * 0.15f, height * 0.25f))
        }
        compose.onNodeWithText("2/2").assertIsDisplayed()
        compose.runOnIdle { size = DpSize(900.dp, 800.dp) }
        compose.onNodeWithTag("photo-add-Inside").performScrollTo()
        compose.onNodeWithText("2/2").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun savedJobOpensSelectedPhotoWithDetailsAndSeparateRemoval() {
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        val photo = savedOutside()
        val saved = listOf(photo, photo.copy(id = "rear"), photo.copy(id = "scratch", kind = "Damage"))
        val content = GalleryContent.job(saved, emptyList(), "Asia/Kolkata")
        compose.setGarageContent {
            GarageTheme {
                PhotoGallery(task, content, {}, {}, null)
                if (task.removalId != null) RemovalConfirmation(task) {}
            }
        }
        compose.onNodeWithTag("photo-add-Outside").performScrollTo().performClick()
        compose.onNodeWithTag("thumbnail-scratch").assertDoesNotExist()
        compose.onNodeWithTag("thumbnail-rear").performScrollTo().performClick()
        compose.onNodeWithText("2/2").assertIsDisplayed()
        compose.onNodeWithText("Photo details").assertIsDisplayed()
        compose.onNodeWithTag("viewer-delete-photo-rear").performClick()
        compose.runOnIdle {
            assertEquals("rear", task.removalId)
            assertEquals(null, task.discarding)
        }
        compose.onNodeWithText("Keep photo").performClick()
        compose.onNodeWithText("Done").performClick()
        compose.onNodeWithTag("thumbnail-rear").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun completedJobStillBrowsesSavedCategoriesWithoutRemoval() {
        photos.bind(ws, SHOWN_JOB, locked = true)
        val task = requireNotNull(photos.task)
        val content = GalleryContent.job(listOf(savedOutside()), emptyList(), "Asia/Kolkata")
        compose.setGarageContent { GarageTheme { PhotoGallery(task, content, {}, {}, null) } }
        compose.onNodeWithTag("photo-add-Inside").assertDoesNotExist()
        compose.onNodeWithTag("photo-more-Outside").assertDoesNotExist()
        compose.onNodeWithTag("delete-photo-front").assertDoesNotExist()
        compose.onNodeWithTag("photo-add-Outside").performClick()
        compose.onNodeWithTag("thumbnail-front").performClick()
        compose.onNodeWithText("Photo details").assertIsDisplayed()
        compose.onNodeWithTag("viewer-delete-photo-front").assertDoesNotExist()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun localPhotoPinOpensStoredCoordinatesAndNeverStartsCapture() {
        val target = "intake:request:vehicle"
        photos.bind(ws, target)
        val task = requireNotNull(photos.task)
        var map: Intent? = null
        val context =
            object : ContextWrapper(compose.activity) {
                override fun startActivity(intent: Intent) {
                    map = intent
                }
            }
        val photo =
            pending.copy(
                jobId = target,
                photoKind = "FuelGauge",
                previewFilePath = "test-preview.jpg",
                sha256Hex = "test",
                latitude = 12.5,
                longitude = 77.25,
                locationSource = "Device",
            )
        var items by mutableStateOf(listOf(photo))
        compose.setGarageContent {
            CompositionLocalProvider(LocalContext provides context) {
                GarageTheme { IntakeGallery(task, items, {}, {}, {}) }
            }
        }
        compose.onNodeWithText("1/7 completed").assertIsDisplayed()
        compose.onNodeWithTag("photo-map").performScrollTo().performClick()
        compose.runOnIdle {
            assertEquals(Intent.ACTION_VIEW, map?.action)
            assertEquals("geo:12.5,77.25?q=12.5,77.25(Fuel%20gauge)", map?.dataString)
            assertTrue(!task.capture.camera && task.discarding == null)
            items = listOf(photo.copy(locationSource = "None", latitude = null, longitude = null))
        }
        compose.onNodeWithTag("photo-map").assertDoesNotExist()
        compose.onNodeWithTag("photo-add-Inside").performScrollTo().performClick()
        compose.onAllNodesWithText("Inside").assertCountEquals(2)
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun guideResumesAtInsideAndOnlyCompletesWithInteriorPhoto() {
        val target = "intake:request:vehicle"
        photos.bind(ws, target)
        val task = requireNotNull(photos.task)
        val photo = pending.copy(jobId = target, previewFilePath = "test-preview.jpg", sha256Hex = "test")
        val existing =
            (listOf("FuelGauge", "Damage") + List(12) { "Outside" }).mapIndexed { index, kind ->
                photo.copy(id = index.toString(), photoKind = kind)
            }
        var items by mutableStateOf(existing)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(size)) {
                GarageTheme { IntakeGallery(task, items, {}, {}, {}) }
            }
        }
        compose.onNodeWithText("6/7 completed").assertIsDisplayed()
        val inside = compose.onNodeWithTag("photo-add-Inside").fetchSemanticsNode()
        val damage = compose.onNodeWithTag("photo-add-Damage").fetchSemanticsNode()
        assertEquals(inside.size.height, damage.size.height)
        compose.onNodeWithTag("guided-card").performClick()
        compose.runOnIdle {
            assertEquals(Prompt.Inside, task.capture.prompt)
            task.capture.next()
            assertTrue(!task.capture.camera)
            items = existing + photo.copy(id = "inside", photoKind = "Inside")
        }
        compose.onNodeWithText("7/7 completed").assertIsDisplayed()
        compose.onNodeWithTag("delete-photo-inside").performScrollTo().assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun populatedCardBrowsesOnlyItsOwnPhotosAndPlusAddsAnother() {
        val target = "intake:request:vehicle"
        photos.bind(ws, target)
        val task = requireNotNull(photos.task)
        val first = pending.copy(jobId = target, previewFilePath = "test-preview.jpg", sha256Hex = "test", photoKind = "FuelGauge")
        val items = listOf(first, first.copy(id = "second"), first.copy(id = "other", photoKind = "Outside"))
        var mounted by mutableStateOf(true)
        compose.setGarageContent { GarageTheme { if (mounted) IntakeGallery(task, items, {}, {}, {}) } }
        compose.onNodeWithTag("photo-add-FuelGauge").performClick()
        compose.onNodeWithTag("intake-viewer").assertDoesNotExist()
        compose.onNodeWithTag("thumbnail-other").assertDoesNotExist()
        compose.onNodeWithTag("thumbnail-second").performScrollTo().performClick()
        compose.onNodeWithTag("intake-image-second").assertIsDisplayed()
        compose.onNodeWithText("2/2").assertIsDisplayed()
        compose
            .onNodeWithTag("viewer-location")
            .assertContentDescriptionEquals("No location")
            .assertIsNotEnabled()
        compose.onNodeWithTag("intake-viewer").performTouchInput { swipeRight() }
        compose.onNodeWithTag("intake-image-" + first.id).assertIsDisplayed()
        compose.runOnIdle { mounted = false }
        compose.onNodeWithTag("intake-viewer").assertDoesNotExist()
        compose.runOnIdle { mounted = true }
        compose.onNodeWithTag("intake-image-" + first.id).assertIsDisplayed()
        compose.onNodeWithText("Done").performClick()
        compose.onNodeWithTag("intake-viewer").assertDoesNotExist()
        compose.onNodeWithTag("thumbnail-second").assertIsDisplayed()
        compose.onNodeWithTag("close-thumbnails").performClick()
        compose.onNodeWithTag("photo-more-FuelGauge").performScrollTo().performClick()
        compose.onAllNodesWithText("Take photo").assertCountEquals(2)
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun expandedAndFullScreenControlsTargetOnlyTheSelectedPhoto() {
        val target = "intake:request:vehicle"
        photos.bind(ws, target)
        val task = requireNotNull(photos.task)
        val first = pending.copy(jobId = target, previewFilePath = "test-preview.jpg", sha256Hex = "test")
        val second = first.copy(id = "gps", locationSource = "Device", latitude = 12.5, longitude = 77.25)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(DpSize(320.dp, 800.dp))) {
                GarageTheme { IntakeGallery(task, listOf(first, second), {}, {}, {}) }
            }
        }
        compose.onNodeWithTag("photo-add-Damage").performScrollTo().performClick()
        val pin = hasTestTag("photo-map")
        compose.onNode(pin and hasAnyAncestor(hasTestTag("thumbnail-" + first.id))).assertDoesNotExist()
        compose.onNode(pin and hasAnyAncestor(hasTestTag("thumbnail-gps"))).performScrollTo().assertIsDisplayed()
        compose.onNodeWithTag("grid-delete-photo-gps").performClick()
        compose.runOnIdle {
            assertEquals(second, task.discarding)
            assertEquals(null, task.viewing)
        }
        compose.onNodeWithText("Keep photo").performClick()
        compose.onNodeWithTag("thumbnail-gps").performTouchInput { click() }
        compose.onNodeWithText("Open in map").assertDoesNotExist()
        compose.onNodeWithText("Delete from phone").assertDoesNotExist()
        val delete = compose.onNodeWithTag("viewer-delete-photo-gps")
        val map = compose.onNodeWithTag("viewer-location")
        delete.assertContentDescriptionEquals("Delete from phone")
        map.assertContentDescriptionEquals("Open in map").assertIsDisplayed()
        val bounds = delete.fetchSemanticsNode().boundsInRoot
        val mapBounds = map.fetchSemanticsNode().boundsInRoot
        val image = compose.onNodeWithTag("intake-image-gps").fetchSemanticsNode()
        assertTrue(bounds.top >= image.boundsInRoot.bottom)
        assertTrue(bounds.width < image.size.width / 4)
        assertTrue(bounds.right < mapBounds.left)
        assertTrue(mapBounds.center.y in bounds.top..bounds.bottom)
        delete.assertIsDisplayed().performClick()
        compose.runOnIdle { assertEquals(second, task.discarding) }
        compose.onNodeWithText("Keep photo").performClick()
        compose.onNodeWithTag("intake-image-gps").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun deleteTargetsTheDisplayedPhotoAndKeepCancels() {
        val target = "intake:request:vehicle"
        photos.bind(ws, target)
        val task = requireNotNull(photos.task)
        val photo = pending.copy(jobId = target, previewFilePath = "test-preview.jpg", sha256Hex = "test")
        val second = photo.copy(id = "b", photoKind = "FuelGauge")
        compose.setGarageContent {
            GarageTheme {
                Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    IntakeGallery(task, listOf(photo, second), {}, {}, {})
                }
            }
        }
        shot("intake")
        compose.onNodeWithTag("delete-photo-b").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(second, task.discarding) }
        compose.onNodeWithText("Keep photo").performClick()
        compose.runOnIdle { assertEquals(null, task.discarding) }
        compose.onNodeWithTag("delete-photo-b").assertExists()
        compose.onNodeWithTag("delete-photo-a").performScrollTo().assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    private fun shot(name: String) {
        val bitmap = compose.onRoot().captureToImage().asAndroidBitmap()
        val directory = InstrumentationRegistry.getInstrumentation().targetContext.filesDir
        File(directory, "photos-$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }
}

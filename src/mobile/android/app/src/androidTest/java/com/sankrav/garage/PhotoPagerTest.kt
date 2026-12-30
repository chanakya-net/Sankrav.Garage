package com.sankrav.garage

import android.Manifest
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.test.waitUntilAtLeastOneExists
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.photos.JobPhotoDto
import com.sankrav.garage.features.photos.GalleryContent
import com.sankrav.garage.features.photos.Kind
import com.sankrav.garage.features.photos.PhotoCamera
import com.sankrav.garage.features.photos.PhotoGallery
import com.sankrav.garage.features.photos.PhotoViewer
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.time.Instant

internal fun savedOutside() =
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

internal class PhotoPagerTest {
    @get:Rule
    val compose = createGarageComposeRule()
    private val photos = testFeatures().tabs.photos
    private val ws = testWorkspace()

    @Test
    fun addingPhotosToVisibleCategoryUpdatesPager() {
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        val first = savedOutside().copy(kind = "Damage")
        var saved by mutableStateOf(listOf(first))
        compose.setGarageContent {
            GarageTheme {
                PhotoGallery(task, GalleryContent.job(saved, emptyList(), "Asia/Kolkata"), {}, {}, null)
            }
        }
        compose.onNodeWithTag("photo-add-Damage").performScrollTo()
        for (count in 2..4) {
            compose.runOnIdle { saved = saved + first.copy(id = "damage-$count") }
            compose.onNodeWithText("1/$count").assertIsDisplayed()
        }
        repeat(3) {
            compose.onNodeWithTag("photo-add-Damage").performTouchInput {
                swipe(Offset(width * 0.85f, height * 0.25f), Offset(width * 0.15f, height * 0.25f))
            }
        }
        compose.onNodeWithText("4/4").assertIsDisplayed()
        compose.runOnIdle { saved = saved.drop(1) }
        compose.onNodeWithText("3/3").assertIsDisplayed()
        compose.runOnIdle { saved = saved.take(2) }
        compose.onNodeWithText("2/2").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun viewerStaysOpenWhenAnotherPhotoArrives() {
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        val first = savedOutside()
        var saved by mutableStateOf(listOf(first))
        compose.setGarageContent {
            val content = GalleryContent.job(saved, emptyList(), "Asia/Kolkata")
            GarageTheme { PhotoViewer(task, content.group(Kind.Outside), 0, "Asia/Kolkata") }
        }
        compose.onNodeWithText("1/1").assertIsDisplayed()
        compose.runOnIdle { saved = saved + first.copy(id = "second") }
        compose.onNodeWithText("1/2").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }

    @Test
    fun doneReturnsToGalleryWhenAnotherPhotoArrives() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        instrumentation.uiAutomation.grantRuntimePermission(context.packageName, Manifest.permission.CAMERA)
        photos.bind(ws, SHOWN_JOB)
        val task = requireNotNull(photos.task)
        val capture = task.capture
        val first = savedOutside().copy(kind = "Damage")
        var saved by mutableStateOf(listOf(first))
        compose.setGarageContent {
            GarageTheme {
                PhotoGallery(task, GalleryContent.job(saved, emptyList(), "Asia/Kolkata"), {}, {}, null)
                if (capture.camera) PhotoCamera(capture, {}, {})
            }
        }
        compose.onNodeWithTag("photo-add-Damage").performScrollTo()
        compose.runOnIdle { capture.start(guided = false) }
        compose.waitUntilAtLeastOneExists(hasTestTag("camera-zoom"), 15_000)
        compose.onNode(hasText(context.getString(R.string.photos_take)) and !hasTestTag("photo-camera")).performScrollTo().performClick()
        compose.waitUntil(15_000) { capture.choosing }
        // Use a saved-photo fixture in place of uploading the camera image to a real job.
        compose.runOnIdle { capture.discard() }
        compose.onNodeWithText(context.getString(R.string.photos_guide_done)).performScrollTo().performClick()
        compose.runOnIdle {
            assertTrue(!capture.camera)
            saved = saved + first.copy(id = "second")
        }
        compose.onNodeWithText("1/2").assertIsDisplayed()
        compose.runOnIdle { photos.reset() }
    }
}

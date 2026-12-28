package com.sankrav.garage

import android.Manifest
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.test.waitUntilAtLeastOneExists
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.features.photos.CameraActions
import com.sankrav.garage.features.photos.IntakePhotos
import com.sankrav.garage.features.photos.Kind
import com.sankrav.garage.features.photos.PhotoPanes
import com.sankrav.garage.features.photos.Prompt
import com.sankrav.garage.features.photos.missingPhotoPermissions
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.io.ByteArrayOutputStream

internal class GuidedCaptureTest {
    @get:Rule
    val compose = createGarageComposeRule()

    @Test
    fun intakeRequestsOnlyMissingPermissionsAndRespectsApproximateLocation() {
        val camera = Manifest.permission.CAMERA
        val location = listOf(Manifest.permission.ACCESS_COARSE_LOCATION, Manifest.permission.ACCESS_FINE_LOCATION)
        assertEquals(listOf(camera) + location, missingPhotoPermissions(false, false).toList())
        assertEquals(location, missingPhotoPermissions(true, false).toList())
        assertEquals(listOf(camera), missingPhotoPermissions(false, true).toList())
        assertTrue(missingPhotoPermissions(true, true).isEmpty())
    }

    @Test
    fun optionalIntakeOffersGalleryCameraAndNextWithoutOpeningTheJob() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext.packageName
        instrumentation.uiAutomation.grantRuntimePermission(app, Manifest.permission.CAMERA)
        instrumentation.uiAutomation.grantRuntimePermission(app, Manifest.permission.ACCESS_COARSE_LOCATION)
        val model = testFeatures().tabs.photos
        val workspace = testWorkspace()
        var next = 0
        compose.setGarageContent {
            GarageTheme {
                IntakePhotos(model, workspace, "intake:request:vehicle") { next++ }
            }
        }
        // The gallery appears only after its first database read, which Compose does not wait for by itself.
        compose.waitUntilAtLeastOneExists(hasTestTag("photo-camera"), 10_000)
        compose.onNodeWithTag("photo-camera").assertIsDisplayed()
        compose.onNodeWithTag("photo-picker").assertIsDisplayed()
        compose.onNodeWithTag("photos-next").performClick()
        compose.runOnIdle {
            assertEquals(1, next)
            assertFalse(requireNotNull(model.task).loading)
            model.reset()
        }
    }

    @Test
    fun guideShowsEachInstructionAndUsesTheMatchingCategory() {
        val model = testFeatures().tabs.photos
        model.bind(testWorkspace(), "intake:guide:vehicle")
        val capture = requireNotNull(model.task).capture
        capture.start(guided = true)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.Locales(LocaleList("en-IN"))) {
                GarageTheme { CameraActions(capture, {}, controller = null, retry = {}, location = {}) }
            }
        }
        val steps =
            listOf(
                "the fuel gauge" to Kind.FuelGauge,
                "the front" to Kind.Outside,
                "the right side" to Kind.Outside,
                "the back" to Kind.Outside,
                "the left side" to Kind.Outside,
                "the interior" to Kind.Inside,
                "any damage" to Kind.Damage,
            )
        steps.forEachIndexed { index, (instruction, kind) ->
            compose.onNodeWithText("Step ${index + 1} of 7").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText("Photograph $instruction").performScrollTo().assertIsDisplayed()
            compose.runOnIdle { assertEquals(kind, capture.prompt?.kind) }
            compose.onNodeWithText("Skip").performScrollTo().performClick()
        }
        compose.runOnIdle {
            assertFalse(capture.camera)
            assertNull(capture.prompt)
            model.reset()
        }
    }

    /** A denied or unavailable camera supplies no controller. The gallery and skip controls must remain usable. */
    @Test
    fun cameraUnavailablePreservesStepAndGalleryAcrossTabletopFold() {
        val model = testFeatures().tabs.photos
        model.bind(testWorkspace(), SHOWN_JOB)
        val capture = requireNotNull(model.task).capture
        capture.start(guided = true)
        var hinge by mutableStateOf<Fold?>(null)
        var picked = 0
        compose.setGarageContent {
            val size = if (hinge == null) DpSize(360.dp, 800.dp) else DpSize(960.dp, 840.dp)
            val config = DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.Locales(LocaleList("en-IN"))
            DeviceConfigurationOverride(config) {
                GarageTheme(Appearance()) {
                    PhotoPanes(hinge, media = {}, actions = {
                        CameraActions(capture, { picked++ }, controller = null, retry = {}, location = {}, failed = true)
                    })
                }
            }
        }
        compose.onNodeWithText("Photograph the fuel gauge").assertIsDisplayed()
        compose.onNodeWithText("Retry").performScrollTo().assertIsDisplayed()
        compose.runOnIdle {
            assertTrue(capture.shutter())
            capture.captured(null)
            assertEquals(R.string.photos_camera_unavailable, capture.problem)
        }
        compose.onNodeWithText("Skip").performScrollTo().performClick()
        // The failed shot belonged to the skipped step, so its error goes with it.
        compose.runOnIdle { assertNull(capture.problem) }
        compose.runOnIdle { hinge = Fold(DpRect(0.dp, 405.dp, 960.dp, 435.dp), vertical = false) }
        compose.onNodeWithText("Photograph the front").performScrollTo().assertIsDisplayed()
        compose.onNodeWithText("From gallery").performScrollTo().performClick()
        compose.runOnIdle { hinge = null }
        compose.onNodeWithText("Photograph the front").performScrollTo().assertIsDisplayed()
        assertEquals(Prompt.Front, capture.prompt)
        assertEquals(1, picked)
        compose.onNodeWithText("Done").performScrollTo().performClick()
        compose.runOnIdle {
            assertFalse(capture.camera)
            model.reset()
        }
    }

    @Test
    fun freeCameraRemainsOpenAndSwitchingCategoryDoesNotRetagPendingShot() {
        val model = testFeatures().tabs.photos
        model.bind(testWorkspace(), SHOWN_JOB)
        val capture = requireNotNull(model.task).capture
        capture.start(guided = false)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.Locales(LocaleList("en-IN"))) {
                GarageTheme(Appearance()) { CameraActions(capture, {}, controller = null, retry = {}, location = {}) }
            }
        }
        compose.runOnIdle { assertTrue(capture.shutter()) }
        compose.onNodeWithTag("category-Damage").performClick()
        compose.runOnIdle {
            assertEquals(Kind.Damage, capture.filter)
            capture.captured(ByteArrayOutputStream())
            // The shutter was pressed on All, so that frame still needs a category.
            assertTrue(capture.choosing)
            capture.discard()
            capture.next()
            assertTrue(capture.camera)
        }
        // Starting CameraX is not a failure, so it never offers Retry.
        compose.onNodeWithText("Retry").assertDoesNotExist()
        compose.onNodeWithText("Take photo").performScrollTo().assertIsNotEnabled()
        compose.onNodeWithTag("category-Outside").performClick()
        compose.runOnIdle {
            assertTrue(capture.shutter())
            capture.captured(null)
        }
        compose.onNodeWithText("Done").performScrollTo().performClick()
        compose.runOnIdle {
            assertFalse(capture.camera)
            assertNull(capture.problem)
            assertEquals(Kind.Outside, capture.filter)
            model.reset()
        }
    }
}

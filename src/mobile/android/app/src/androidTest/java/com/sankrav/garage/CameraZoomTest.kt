package com.sankrav.garage

import android.Manifest
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.pinch
import androidx.compose.ui.test.waitUntilAtLeastOneExists
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.features.photos.PhotoCamera
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

internal class CameraZoomTest {
    @get:Rule
    val compose = createGarageComposeRule()

    @Test
    fun pinchChangesCameraZoomAndResetRestoresDefaultAfterCapture() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        instrumentation.uiAutomation.grantRuntimePermission(context.packageName, Manifest.permission.CAMERA)
        val model = testFeatures().tabs.photos
        model.bind(testWorkspace(), "intake:zoom:vehicle")
        val capture = requireNotNull(model.task).capture
        capture.start(guided = false)
        compose.setGarageContent {
            GarageTheme { PhotoCamera(capture, {}, {}) }
        }
        compose.waitUntilAtLeastOneExists(hasTestTag("camera-zoom"), 15_000)
        val initial = ratio()
        compose.onNodeWithContentDescription(context.getString(R.string.photos_zoom_in)).performClick()
        val stepped = ratio()
        assertTrue(stepped > initial)
        compose.onNodeWithContentDescription(context.getString(R.string.photos_zoom_out)).performClick()
        assertTrue(ratio() < stepped)
        compose.onNodeWithTag("camera-zoom").performClick()
        scale(0.08f, 0.38f)
        val enlarged = ratio()
        assertTrue(enlarged > initial)
        compose.onNodeWithText(context.getString(R.string.photos_take)).performClick()
        compose.waitUntil(15_000) { capture.choosing }
        compose.runOnIdle { capture.discard() }
        assertEquals(enlarged, ratio(), 0.01f)
        scale(0.35f, 0.18f)
        assertTrue(ratio() < enlarged)
        compose.onNodeWithContentDescription(context.getString(R.string.photos_zoom_in)).performClick()
        compose.onNodeWithTag("camera-zoom").performClick()
        assertEquals(initial, ratio(), 0.01f)
        compose.runOnIdle { model.reset() }
    }

    private fun ratio(): Float {
        val node = compose.onNodeWithTag("camera-zoom").fetchSemanticsNode()
        return node.config[SemanticsProperties.Text]
            .single()
            .text
            .removeSuffix("×")
            .toFloat()
    }

    private fun scale(
        from: Float,
        to: Float,
    ) {
        compose.onNodeWithTag("camera-preview").performTouchInput {
            val start = Offset(width * from, 0f)
            val end = Offset(width * to, 0f)
            pinch(start0 = center - start, end0 = center - end, start1 = center + start, end1 = center + end)
        }
    }
}

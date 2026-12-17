package com.sankrav.garage

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.click
import androidx.compose.ui.test.getUnclippedBoundsInRoot
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextInputSelection
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.unit.dp
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.FuelGauge
import com.sankrav.garage.core.ui.FuelGaugeText
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.SecretToggle
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

internal class SharedComponentsTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val fuelText = FuelGaugeText("Fuel", "Clear") { level -> level?.let { "$it of 8" } ?: "Not recorded" }

    @Test
    fun fuelGaugeActsAsSliderWithNineStops() {
        var level by mutableStateOf<Int?>(4)
        compose.setGarageContent {
            GarageTheme { FuelGauge(level = level, onLevelChange = { level = it }, text = fuelText) }
        }
        val gauge = compose.onNodeWithContentDescription("Fuel")
        gauge.assert(SemanticsMatcher.expectValue(SemanticsProperties.ProgressBarRangeInfo, ProgressBarRangeInfo(4f, 0f..8f, 7)))
        gauge.assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, "4 of 8"))
        gauge.performSemanticsAction(SemanticsActions.SetProgress) { assertTrue(it(6f)) }
        compose.runOnIdle { assertEquals(6, level) }
        gauge.performTouchInput { click(Offset(width - 1f, centerY)) }
        compose.runOnIdle { assertEquals(8, level) }
        gauge.performTouchInput { click(Offset(1f, centerY)) }
        compose.runOnIdle { assertEquals(0, level) }
        compose.onNodeWithText("Clear").performClick()
        compose.runOnIdle { assertNull(level) }
        gauge.assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, "Not recorded"))
    }

    @Test
    fun fuelGaugeWorksAtDoubleText() {
        var level by mutableStateOf<Int?>(null)
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.FontScale(2f)) {
                GarageTheme {
                    Box(Modifier.width(320.dp)) { FuelGauge(level = level, onLevelChange = { level = it }, text = fuelText) }
                }
            }
        }
        compose.onNodeWithText("Not recorded").assertIsDisplayed()
        compose.onNodeWithContentDescription("Fuel").assertIsDisplayed().performTouchInput { click(Offset(width / 2f, centerY)) }
        compose.runOnIdle { assertEquals(4, level) }
        compose.onNodeWithText("Clear").assertIsDisplayed()
    }

    @Test
    fun passwordToggleKeepsCursorAndFocus() {
        var value by mutableStateOf("")
        val spec = FieldSpec(label = "Password", secret = SecretToggle(show = "Show password", hide = "Hide password"))
        compose.setGarageContent {
            GarageTheme { GarageTextField(value = value, onValueChange = { value = it }, spec = spec) }
        }
        val field = compose.onNode(hasSetTextAction())
        field.performClick()
        field.performTextInput("secret12")
        compose.runOnIdle { assertEquals("secret12", value) }
        field.performTextInputSelection(TextRange(3))
        compose.onNodeWithContentDescription("Show password").performClick()
        field.assertIsFocused()
        field.assert(SemanticsMatcher.expectValue(SemanticsProperties.TextSelectionRange, TextRange(3)))
        compose.onNodeWithContentDescription("Hide password").performClick()
        field.assertIsFocused()
        field.assert(SemanticsMatcher.expectValue(SemanticsProperties.TextSelectionRange, TextRange(3)))
        compose.runOnIdle { assertEquals("secret12", value) }
    }

    // A compact plate is one 26 dp line at 1x. At 2x in a narrow column it must grow and wrap between groups, never clip.
    @Test
    fun plateBadgeStaysReadableAtDoubleText() {
        compose.setGarageContent {
            DeviceConfigurationOverride(DeviceConfigurationOverride.FontScale(2f)) {
                GarageTheme(Appearance(mode = Brightness.Dark)) {
                    Column(Modifier.width(180.dp)) { PlateBadge(registration = "MH12AB1234") }
                }
            }
        }
        val plate = compose.onNodeWithContentDescription("MH 12 AB 1234").assertIsDisplayed().assertHeightIsAtLeast(52.dp)
        val bounds = plate.getUnclippedBoundsInRoot()
        assertTrue("plate overflows its column: $bounds", bounds.right - bounds.left <= 181.dp)
    }
}

package com.sankrav.garage

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.Locales
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.then
import androidx.compose.ui.text.intl.LocaleList
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

internal class FoldableTransitionTest {
    @get:Rule
    val compose = createGarageComposeRule()

    private val small = DpSize(360.dp, 800.dp)
    private val large = DpSize(960.dp, 840.dp)
    private val short = DpSize(800.dp, 360.dp)
    private val book = Fold(DpRect(465.dp, 0.dp, 495.dp, 840.dp), vertical = true)
    private val tabletop = Fold(DpRect(0.dp, 405.dp, 960.dp, 435.dp), vertical = false)
    private val features = testFeatures()
    private var size by mutableStateOf(small)
    private var locale by mutableStateOf("en-IN")
    private var fold by mutableStateOf<Fold?>(null)
    private var state by mutableStateOf(GarageState(appearance = Appearance(), session = SessionState.SignedOut()))

    private fun setup(initial: GarageState) {
        state = initial
        compose.setGarageContent {
            val config = DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.Locales(LocaleList(locale))
            DeviceConfigurationOverride(config) {
                GarageTheme(state.appearance ?: Appearance()) {
                    WindowContent(state, ::dispatch, features, fold)
                }
            }
        }
    }

    private fun dispatch(action: ShellAction) {
        state =
            when (action) {
                is ShellAction.Navigate -> state.copy(destination = action.destination)
                ShellAction.OpenPreferences -> state.copy(preferences = true)
                ShellAction.ClosePreferences -> state.copy(preferences = false)
                is ShellAction.UpdateAppearance -> state.copy(appearance = action.appearance)
                else -> state
            }
    }

    private fun resize(
        dimensions: DpSize,
        hinge: Fold? = null,
    ) {
        compose.runOnIdle {
            size = dimensions
            fold = hinge
        }
        compose.waitForIdle()
        compose.onNodeWithTag("task").assertIsDisplayed()
    }

    @Test
    fun sharedPhoneSettingSurvivesUnfoldPosturesLocaleAndShortWindows() {
        setup(GarageState(appearance = Appearance(), session = SessionState.SignedOut()))
        compose.onNodeWithTag("companion").assertDoesNotExist()
        compose.waitUntil(5_000) { !features.auth.state.value.busy }
        val initial = features.auth.state.value.shared
        if (!initial) {
            compose.onNodeWithTag("shared-phone").performClick()
            compose.onNodeWithTag("confirm-shared").performClick()
        }
        compose.waitUntil(5_000) { features.auth.state.value.shared && !features.auth.state.value.busy }
        resize(large)
        compose.onNodeWithTag("companion").assertIsDisplayed()
        resize(large, book)
        compose.onNodeWithTag("companion").assertIsDisplayed()
        compose.runOnIdle { locale = "hi-IN" }
        resize(large, tabletop)
        compose.onNodeWithTag("companion").assertIsDisplayed()
        resize(short)
        compose.onNodeWithTag("companion").assertDoesNotExist()
        resize(small)
        compose.onNodeWithTag("shared-phone").assertIsOn()
        if (!initial) compose.onNodeWithTag("shared-phone").performClick()
        compose.waitUntil(5_000) { !features.auth.state.value.busy }
    }

    @Test
    fun shellKeepsTheDestinationWhileNavigationMovesBetweenBarAndRail() {
        setup(GarageState(appearance = Appearance(), session = SessionState.Active(testWorkspace())))
        compose.onNodeWithTag("nav-Settings").performClick()
        assertEquals(Destination.Settings, state.destination)
        compose.onNodeWithTag("settings-Language").assertIsDisplayed()
        resize(large)
        compose.onNodeWithTag("settings-Language").assertIsDisplayed()
        resize(large, book)
        resize(large, tabletop)
        resize(small)
        compose.onNodeWithTag("settings-Language").assertIsDisplayed()
        assertEquals(Destination.Settings, state.destination)
        compose.onNodeWithTag("workshop-switcher").assertIsDisplayed()
    }

    @Test
    fun preferencesBeforeSignInKeepTheSignInStep() {
        setup(GarageState(appearance = Appearance(), session = SessionState.SignedOut()))
        compose.onNodeWithTag("preferences").performClick()
        compose.onNodeWithTag("settings-Language").assertIsDisplayed()
        resize(large, book)
        compose.onNodeWithTag("settings-Language").assertIsDisplayed()
        compose.runOnIdle { dispatch(ShellAction.ClosePreferences) }
        compose.onNodeWithTag("sign-in").assertIsDisplayed()
    }

    @Test
    fun libraryLicencesShowBothBundledNotices() {
        setup(GarageState(appearance = Appearance(), session = SessionState.SignedOut()))
        compose.onNodeWithTag("preferences").performClick()
        compose.onNodeWithTag("settings-Libraries").performScrollTo().performClick()
        compose.waitUntil(5_000) {
            compose.onAllNodesWithText("CameraX — libyuv", substring = true).fetchSemanticsNodes().isNotEmpty()
        }
        compose.onNodeWithText("Checker Framework qualifiers", substring = true).assertExists()
    }
}

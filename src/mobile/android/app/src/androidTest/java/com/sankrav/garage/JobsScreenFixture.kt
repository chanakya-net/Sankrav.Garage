package com.sankrav.garage

import android.view.View
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.unit.DpRect
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.height
import androidx.compose.ui.unit.width
import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.features.jobs.JobsRoute
import com.sankrav.garage.theme.Appearance
import com.sankrav.garage.theme.Brightness
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.GarageTheme
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.resolveLayout
import org.junit.After
import org.junit.Rule

internal abstract class JobsScreenFixture {
    @get:Rule
    val compose = createGarageComposeRule()

    protected val phone = DpSize(360.dp, 800.dp)
    protected val unfolded = DpSize(884.dp, 784.dp)
    private var size by mutableStateOf(phone)
    private var fold by mutableStateOf<Fold?>(null)
    protected var appearance by mutableStateOf(Appearance(mode = Brightness.Light))
    protected var fontScale by mutableFloatStateOf(1f)
    private val fixtures = mutableListOf<AutoCloseable>()
    protected val context = InstrumentationRegistry.getInstrumentation().targetContext
    protected var view: View? = null

    @After
    fun close() = fixtures.forEach { it.close() }

    protected fun open(
        role: String = "Adviser",
        rows: List<String> = sampleBook(),
        detailJson: String = shownDetail(),
    ): JobsFixture {
        val server = dashboardServer(rows, detailJson)
        val fixture = JobsFixture(server, role).also(fixtures::add)
        compose.setGarageContent {
            val config = DeviceConfigurationOverride.ForcedSize(size) then DeviceConfigurationOverride.FontScale(fontScale)
            DeviceConfigurationOverride(config) {
                GarageTheme(appearance) {
                    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                        BoxWithConstraints(Modifier.fillMaxSize()) {
                            val layout = resolveLayout(DpSize(maxWidth, maxHeight), fold, LocalDensity.current.fontScale)
                            val list = layout.list
                            val detail = layout.detail
                            val area =
                                if (list != null &&
                                    detail != null
                                ) {
                                    DpRect(list.left, list.top, detail.right, detail.bottom)
                                } else {
                                    layout.primary
                                }
                            CompositionLocalProvider(LocalAdaptiveLayout provides layout) {
                                view = LocalView.current
                                Box(Modifier.offset(area.left, area.top).size(area.width, area.height)) {
                                    JobsRoute(fixture.model, fixture.workspace, onNewJob = {})
                                }
                            }
                        }
                    }
                }
            }
        }
        compose.waitUntil(TIMEOUT_MS) { fixture.model.state.value.book.book != null }
        return fixture
    }

    protected fun waitFor(tag: String) = compose.waitUntil(TIMEOUT_MS) { compose.onAllNodesWithTag(tag).fetchSemanticsNodes().isNotEmpty() }

    protected fun openShownJob() {
        compose.onNodeWithTag("job-" + SHOWN_JOB).performClick()
        waitFor("job-detail")
    }

    protected fun showHistory() {
        compose.onNodeWithTag("tab-History").performScrollTo().performClick()
    }

    protected fun details() {
        compose.onNodeWithTag("job-options").performClick()
        waitFor("dial")
    }

    protected fun resize(
        next: DpSize,
        hinge: Fold? = null,
    ) {
        compose.runOnIdle {
            size = next
            fold = hinge
        }
        compose.waitForIdle()
    }

    protected companion object {
        const val TIMEOUT_MS = 10_000L
    }
}

package com.sankrav.garage

import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.view.View
import androidx.compose.ui.test.junit4.ComposeTestRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue

/** Drives the device's real soft keyboard over the window that holds [view]. */
internal class SoftKeyboard(
    private val compose: ComposeTestRule,
    private val view: () -> View?,
) {
    private val height: Int
        get() = view()?.let { ViewCompat.getRootWindowInsets(it)?.getInsets(WindowInsetsCompat.Type.ime())?.bottom } ?: 0

    /** Devices and emulators with a hardware keyboard otherwise never show the soft keyboard at all. */
    fun allowed(block: () -> Unit) {
        shell("$SETTING 1")
        try {
            block()
        } finally {
            shell("$SETTING 0")
        }
    }

    /**
     * Taps the field [tag] until the keyboard opens. Android can stop the keyboard's process on a busy device and then
     * leaves the first request pending. It reconnects only on a later request.
     */
    fun open(tag: String) {
        repeat(TAPS) {
            if (height > 0) return
            compose.onNodeWithTag(tag).performClick()
            val retryAt = SystemClock.uptimeMillis() + RETRY_MS
            compose.waitUntil(TIMEOUT_MS) { height > 0 || SystemClock.uptimeMillis() >= retryAt }
        }
        assertTrue("The keyboard did not open after $TAPS taps", height > 0)
    }

    /** The keyboard's height and the node [tag] move separately while it opens, so the node must stay clear for a while. */
    fun waitUntilItClears(tag: String) {
        val window = checkNotNull(view()).rootView.height
        var clearSince = Long.MAX_VALUE
        compose.waitUntil("$tag stays above the open keyboard", TIMEOUT_MS) {
            val node = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInWindow
            val now = SystemClock.uptimeMillis()
            val clear = height > 0 && node.bottom <= window - height + 1
            clearSince = if (clear) minOf(clearSince, now) else Long.MAX_VALUE
            clear && now - clearSince >= SETTLED_MS
        }
    }

    /** Runs [command], which must print nothing, and waits for it to finish. */
    private fun shell(command: String) {
        val output = InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand(command)
        val printed = ParcelFileDescriptor.AutoCloseInputStream(output).bufferedReader().use { it.readText() }
        assertEquals(command, "", printed)
    }

    private companion object {
        const val SETTING = "settings put secure show_ime_with_hard_keyboard"
        const val TIMEOUT_MS = 15_000L
        const val RETRY_MS = 5_000L
        const val TAPS = 6
        const val SETTLED_MS = 1_000L
    }
}

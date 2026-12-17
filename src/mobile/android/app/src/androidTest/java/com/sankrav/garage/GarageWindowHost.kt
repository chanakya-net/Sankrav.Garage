package com.sankrav.garage

import android.content.ComponentName
import android.content.pm.PackageManager
import androidx.activity.ComponentActivity
import androidx.compose.runtime.Composable
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule

/** A compose rule whose host activity can be given MainActivity's window (see [setGarageContent]). */
internal fun createGarageComposeRule() = createAndroidComposeRule<ComponentActivity>()

/**
 * Sets [content] in a host with the app's own window: edge to edge, with MainActivity's manifest keyboard mode. The
 * plain test activity fits system windows instead, which on API 33 pans the window for the keyboard and hides the
 * insets screens clear themselves, so inset-dependent tests would measure a window the app never has.
 */
internal fun AndroidComposeTestRule<*, ComponentActivity>.setGarageContent(content: @Composable () -> Unit) {
    runOnUiThread {
        val host = activity
        val main = ComponentName(host, MainActivity::class.java)
        val manifest = host.packageManager.getActivityInfo(main, PackageManager.ComponentInfoFlags.of(0))
        host.applyGarageWindow()
        host.window.setSoftInputMode(manifest.softInputMode)
    }
    setContent(content)
}

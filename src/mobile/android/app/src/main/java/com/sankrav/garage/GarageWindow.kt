package com.sankrav.garage

import androidx.activity.ComponentActivity
import androidx.activity.enableEdgeToEdge

/**
 * The window every screen is built for: drawn edge to edge, so system bars and the keyboard arrive as insets and each
 * region clears them itself (the manifest adds adjustResize). MainActivity applies it; UI tests apply it, with the
 * manifest's keyboard mode, to their host so insets behave as in the app on every API level.
 */
internal fun ComponentActivity.applyGarageWindow() = enableEdgeToEdge()

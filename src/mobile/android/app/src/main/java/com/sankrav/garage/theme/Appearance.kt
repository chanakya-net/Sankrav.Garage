package com.sankrav.garage.theme

import android.content.Context
import androidx.core.content.edit
import com.sankrav.garage.R
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal enum class Brightness(
    val label: Int,
) {
    System(R.string.theme_system),
    Light(R.string.theme_light),
    Dark(R.string.theme_dark),
}

internal data class Appearance(
    val palette: String = WebTokens.palettes.keys.first(),
    val mode: Brightness = Brightness.System,
)

internal class AppearanceStore(
    private val app: Context,
) {
    suspend fun load(): Appearance =
        withContext(Dispatchers.IO) {
            val prefs = app.getSharedPreferences(FILE, Context.MODE_PRIVATE)
            val palette = prefs.getString("palette", null)?.takeIf { it in WebTokens.palettes }
            val mode = Brightness.entries.find { it.name == prefs.getString("brightness", null) }
            Appearance(palette ?: WebTokens.palettes.keys.first(), mode ?: Brightness.System)
        }

    suspend fun save(appearance: Appearance) =
        withContext(Dispatchers.IO) {
            app.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit {
                putString("palette", appearance.palette)
                putString("brightness", appearance.mode.name)
            }
        }

    private companion object {
        const val FILE = "appearance"
    }
}

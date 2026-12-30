package com.sankrav.garage

import androidx.compose.material3.ColorScheme
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import com.sankrav.garage.features.work.workCardTint
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.WebTokens
import com.sankrav.garage.theme.contrast
import com.sankrav.garage.theme.garageColorScheme
import com.sankrav.garage.theme.tone
import org.junit.Assert.assertTrue
import org.junit.Test

internal class ThemeContrastTest {
    private val modes = listOf(false, true)

    private fun each(check: (palette: String, dark: Boolean) -> Unit) {
        for (palette in WebTokens.palettes.keys) for (dark in modes) check(palette, dark)
    }

    private fun assertContrast(
        name: String,
        foreground: Color,
        background: Color,
        minimum: Float,
    ) {
        val ratio = contrast(foreground, background)
        assertTrue("$name is $ratio:1, needs $minimum:1", ratio >= minimum)
    }

    private fun containers(scheme: ColorScheme) =
        listOf(
            scheme.surfaceContainerLowest,
            scheme.surfaceContainerLow,
            scheme.surfaceContainer,
            scheme.surfaceContainerHigh,
            scheme.surfaceContainerHighest,
        )

    @Test
    fun materialRolesMeetTextContrast() {
        each { palette, dark ->
            val s = garageColorScheme(palette, dark)
            val id = "$palette/${if (dark) "dark" else "light"}"
            val pairs =
                listOf(
                    "onPrimary" to (s.onPrimary to s.primary),
                    "onPrimaryContainer" to (s.onPrimaryContainer to s.primaryContainer),
                    "onSecondary" to (s.onSecondary to s.secondary),
                    "onSecondaryContainer" to (s.onSecondaryContainer to s.secondaryContainer),
                    "onTertiary" to (s.onTertiary to s.tertiary),
                    "onTertiaryContainer" to (s.onTertiaryContainer to s.tertiaryContainer),
                    "onError" to (s.onError to s.error),
                    "onErrorContainer" to (s.onErrorContainer to s.errorContainer),
                    "onBackground" to (s.onBackground to s.background),
                    "inverseOnSurface" to (s.inverseOnSurface to s.inverseSurface),
                    "inversePrimary" to (s.inversePrimary to s.inverseSurface),
                    "primary on surface" to (s.primary to s.surface),
                    "error on surface" to (s.error to s.surface),
                )
            for ((name, pair) in pairs) assertContrast("$id $name", pair.first, pair.second, 4.5f)
            for (container in containers(s) + s.surface + s.surfaceVariant) {
                assertContrast("$id onSurface", s.onSurface, container, 4.5f)
                assertContrast("$id onSurfaceVariant", s.onSurfaceVariant, container, 4.5f)
                assertContrast("$id outline", s.outline, container, 3f)
            }
        }
    }

    @Test
    fun selectionIndicatorsStandOutFromTheirBars() {
        each { palette, dark ->
            val s = garageColorScheme(palette, dark)
            val id = "$palette/${if (dark) "dark" else "light"}"
            assertContrast("$id switch track", s.primary, s.surfaceContainerHighest, 3f)
            assertTrue("$id indicator matches bar", s.secondaryContainer != s.surfaceContainer)
            assertTrue("$id selected chip matches page", s.secondaryContainer != s.surface)
        }
    }

    @Test
    fun surfaceContainersRiseInTone() {
        each { palette, dark ->
            val levels = containers(garageColorScheme(palette, dark)).map { it.luminance() }
            val rising = if (dark) levels.zipWithNext { a, b -> b >= a } else levels.zipWithNext { a, b -> b <= a }
            assertTrue("$palette dark=$dark containers $levels", rising.all { it })
        }
    }

    @Test
    fun workCardsKeepReadableTextAcrossStatuses() {
        each { palette, dark ->
            val scheme = garageColorScheme(palette, dark)
            val colors = WebTokens.resolve(palette, dark)
            for (tone in listOf(Tone.Success, Tone.Info, Tone.Danger)) {
                val pair = colors.tone(tone)
                val card = workCardTint(pair.accent, scheme.surfaceContainerLowest)
                val id = "$palette dark=$dark $tone"
                assertContrast("$id name", scheme.onSurface, card, 4.5f)
                assertContrast("$id details", scheme.onSurfaceVariant, card, 4.5f)
                assertContrast("$id status", pair.content, scheme.surfaceContainerLowest, 4.5f)
            }
        }
    }

    @Test
    fun statusTonesMeetContrastInEveryPalette() {
        each { palette, dark ->
            val colors = WebTokens.resolve(palette, dark)
            for (tone in Tone.entries) {
                val pair = colors.tone(tone)
                val id = "$palette dark=$dark $tone"
                assertContrast("$id text", pair.content, pair.container, 4.5f)
                assertContrast("$id accent on surface", pair.accent, colors.surface, 3f)
                assertContrast("$id accent on page", pair.accent, colors.bg, 3f)
            }
        }
    }
}

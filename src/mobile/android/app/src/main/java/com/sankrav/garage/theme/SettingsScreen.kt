package com.sankrav.garage.theme

import android.app.LocaleConfig
import android.app.LocaleManager
import android.os.LocaleList
import androidx.activity.compose.BackHandler
import androidx.annotation.StringRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.OptionRow
import com.sankrav.garage.core.ui.SectionHeader
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private enum class PreferencePage(
    @StringRes val title: Int,
) {
    Appearance(R.string.theme_appearance),
    Language(R.string.language_label),
    License(R.string.font_licenses),
    Libraries(R.string.library_licenses),
}

@Composable
internal fun SettingsScreen(
    appearance: Appearance,
    update: (Appearance) -> Unit,
    dismiss: (() -> Unit)?,
    account: @Composable () -> Unit = {},
) {
    var page by rememberSaveable { mutableStateOf(PreferencePage.Appearance) }
    val home = { page = PreferencePage.Appearance }
    BackHandler(page != PreferencePage.Appearance, home)
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        TopAppBar(
            title = { Text(stringResource(page.title), style = MaterialTheme.typography.headlineSmall) },
            navigationIcon = {
                if (page != PreferencePage.Appearance) {
                    IconButton(onClick = home) {
                        Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back))
                    }
                }
            },
            actions = {
                if (dismiss != null) {
                    TextButton(onClick = dismiss) { Text(stringResource(R.string.done)) }
                }
            },
            windowInsets = WindowInsets(0),
        )
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        key(page) {
            Column(
                modifier =
                    Modifier
                        .widthIn(max = Scale.form)
                        .fillMaxWidth()
                        .verticalScroll(rememberScrollState())
                        .padding(horizontal = Scale.gap, vertical = Scale.field),
                verticalArrangement = Arrangement.spacedBy(Scale.field),
            ) {
                when (page) {
                    PreferencePage.Appearance -> {
                        AppearanceOptions(appearance, update) { page = it }
                        account()
                    }

                    PreferencePage.Language -> {
                        Languages()
                    }

                    PreferencePage.License -> {
                        LicenseText()
                    }

                    PreferencePage.Libraries -> {
                        LicenseText("camera-licenses.txt", "checker-qual-license.txt", "firebase-licenses.txt", "damage-licenses.txt")
                    }
                }
            }
        }
    }
}

@Composable
private fun AppearanceOptions(
    appearance: Appearance,
    update: (Appearance) -> Unit,
    open: (PreferencePage) -> Unit,
) {
    val language = LocalConfiguration.current.locales[0]
    val dark = appearance.isDark()
    val scheme = MaterialTheme.colorScheme
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.padding(Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            SectionHeader(stringResource(R.string.theme_mode))
            ModeChoice(appearance.mode) { update(appearance.copy(mode = it)) }
            Spacer(Modifier.height(Scale.xs))
            SectionHeader(stringResource(R.string.theme_palette))
            Column(Modifier.selectableGroup()) {
                WebTokens.palettes.entries.forEach { (id, name) ->
                    val preview = WebTokens.resolve(id, dark)
                    OptionRow(
                        text = if (id == "ib-default") stringResource(R.string.palette_default) else name,
                        selected = appearance.palette == id,
                        onClick = { update(appearance.copy(palette = id)) },
                        trailing = { ColorSwatch(primary = preview.primary, surface = preview.bg) },
                    )
                }
            }
        }
    }
    Surface(
        Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth()) {
            PreferenceLink(PreferencePage.Language, language.getDisplayLanguage(language), open)
            Divider()
            PreferenceLink(PreferencePage.License, "${WebTokens.fontDisplay} · ${WebTokens.fontBody} · SIL OFL", open)
            Divider()
            PreferenceLink(PreferencePage.Libraries, "CameraX · libyuv · Checker Framework · Firebase · LiteRT · RF-DETR", open)
        }
    }
}

@Composable
private fun ModeChoice(
    mode: Brightness,
    select: (Brightness) -> Unit,
) {
    val modes = Brightness.entries
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        modes.forEachIndexed { index, option ->
            SegmentedButton(
                selected = option == mode,
                onClick = { select(option) },
                shape = SegmentedButtonDefaults.itemShape(index, modes.size),
                modifier = Modifier.heightIn(min = Scale.target),
                enabled = !LocalBusy.current,
            ) { Text(stringResource(option.label)) }
        }
    }
}

@Composable
private fun Divider() = HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)

@Composable
private fun PreferenceLink(
    page: PreferencePage,
    value: String,
    open: (PreferencePage) -> Unit,
) {
    ListItem(
        onClick = { open(page) },
        modifier = Modifier.testTag("settings-${page.name}"),
        supportingContent = { Text(value) },
        trailingContent = { Icon(painterResource(R.drawable.ic_chevron_right), null, Modifier.size(Scale.icon)) },
        colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainerLowest),
    ) {
        Text(stringResource(page.title), style = MaterialTheme.typography.titleSmall)
    }
}

@Composable
private fun Languages() {
    val app = LocalContext.current
    val locales by produceState(emptyList<java.util.Locale>(), app) {
        value =
            withContext(Dispatchers.IO) {
                val supported = LocaleConfig(app).supportedLocales ?: LocaleList.getEmptyLocaleList()
                List(supported.size()) { supported[it] }.sortedBy { it.language }
            }
    }
    val current = LocalConfiguration.current.locales[0]
    Column(Modifier.selectableGroup()) {
        locales.forEach { locale ->
            OptionRow(
                text = locale.getDisplayLanguage(locale),
                selected = current.language == locale.language,
                onClick = { app.getSystemService(LocaleManager::class.java).applicationLocales = LocaleList(locale) },
            )
        }
    }
}

@Composable
private fun LicenseText(vararg assets: String) {
    val resources = LocalResources.current
    val license by produceState("", resources) {
        value =
            withContext(Dispatchers.IO) {
                if (assets.isEmpty()) {
                    resources.openRawResource(R.raw.font_license).bufferedReader().use { it.readText() }
                } else {
                    assets.joinToString("\n\n") {
                        resources.assets
                            .open(it)
                            .bufferedReader()
                            .use { reader -> reader.readText() }
                    }
                }
            }
    }
    Text(license, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

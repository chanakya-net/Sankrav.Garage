package com.sankrav.garage.features.auth

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.authBackdropBrush

@Composable
internal fun AuthRoute(
    model: AuthModel,
    reason: SignedOutReason,
    onPreferences: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    val compact = LocalAdaptiveLayout.current?.companion == null
    CompositionLocalProvider(LocalBusy provides state.busy) {
        BoxWithConstraints(Modifier.fillMaxSize().background(authBackdropBrush())) {
            val minHeight = maxHeight
            val showHero = compact && minHeight >= Scale.short
            Column(
                modifier = Modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Column(
                    modifier =
                        Modifier
                            .widthIn(max = Scale.form)
                            .fillMaxWidth()
                            .heightIn(min = minHeight)
                            .padding(horizontal = Scale.gutter, vertical = Scale.gap),
                    verticalArrangement = Arrangement.SpaceBetween,
                ) {
                    AuthHeader(showBrand = compact && !showHero, onPreferences = onPreferences)
                    if (showHero) {
                        AuthHero(Modifier.padding(vertical = Scale.gap))
                        SignInCard(model, state, reason)
                    } else {
                        SignInCard(model, state, reason, Modifier.padding(vertical = Scale.gap))
                        Spacer(Modifier.height(Scale.gap))
                    }
                }
            }
        }
    }
}

@Composable
private fun SignInCard(
    model: AuthModel,
    state: AuthUiState,
    reason: SignedOutReason,
    modifier: Modifier = Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(Scale.gutter),
            verticalArrangement = Arrangement.spacedBy(Scale.field),
        ) {
            SignInForm(model, state, reason)
        }
    }
}

/** The companion pane on unfolded and wide windows: the brand mark, headline and highlights card. */
@Composable
internal fun AuthCompanion() {
    Box(
        modifier =
            Modifier
                .fillMaxSize()
                .background(authBackdropBrush())
                .verticalScroll(rememberScrollState())
                .padding(Scale.section),
        contentAlignment = Alignment.Center,
    ) {
        AuthHero(Modifier.widthIn(max = Scale.form).fillMaxWidth())
    }
}

@Composable
private fun AuthHero(modifier: Modifier = Modifier) {
    val scheme = MaterialTheme.colorScheme
    Column(modifier = modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Scale.gap)) {
        Surface(
            shape = Scale.card,
            color = scheme.surfaceContainerLowest,
            border = BorderStroke(Scale.stroke, scheme.outlineVariant),
        ) {
            Image(
                painter = painterResource(R.drawable.brand_symbol),
                contentDescription = null,
                modifier = Modifier.padding(Scale.sm).size(Scale.authEmblem).clip(Scale.tile),
            )
        }
        Text(
            text = stringResource(R.string.auth_panel_heading),
            style = MaterialTheme.typography.headlineLarge,
            color = scheme.onSurface,
        )
        AuthHighlightsCard()
    }
}

@Composable
private fun AuthHighlightsCard() {
    val scheme = MaterialTheme.colorScheme
    val highlights =
        listOf(
            R.drawable.ic_group to R.string.auth_panel_point_roles,
            R.drawable.ic_translate to R.string.auth_panel_point_languages,
        )
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = Scale.card,
        color = scheme.surfaceContainerLowest,
        border = BorderStroke(Scale.stroke, scheme.outlineVariant),
    ) {
        Column(Modifier.fillMaxWidth()) {
            highlights.forEachIndexed { index, (icon, text) ->
                if (index > 0) {
                    HorizontalDivider(
                        modifier = Modifier.padding(horizontal = Scale.gap),
                        thickness = Scale.divider,
                        color = scheme.outlineVariant,
                    )
                }
                Row(
                    modifier = Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.cardPad),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(Scale.field),
                ) {
                    Surface(
                        modifier = Modifier.size(Scale.avatar),
                        shape = Scale.pill,
                        color = scheme.primaryContainer,
                        contentColor = scheme.onPrimaryContainer,
                    ) {
                        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            Icon(painterResource(icon), contentDescription = null, modifier = Modifier.size(Scale.icon))
                        }
                    }
                    Text(
                        text = stringResource(text),
                        modifier = Modifier.weight(1f),
                        style = MaterialTheme.typography.bodyMedium,
                        color = scheme.onSurface,
                    )
                }
            }
        }
    }
}

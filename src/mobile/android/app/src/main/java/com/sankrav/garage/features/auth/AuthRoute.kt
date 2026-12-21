package com.sankrav.garage.features.auth

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.auth.SignedOutReason
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.theme.LocalAdaptiveLayout
import com.sankrav.garage.theme.Scale

@Composable
internal fun AuthRoute(
    model: AuthModel,
    reason: SignedOutReason,
    onPreferences: () -> Unit,
) {
    val state by model.state.collectAsStateWithLifecycle()
    val compact = LocalAdaptiveLayout.current?.companion == null
    CompositionLocalProvider(LocalBusy provides state.busy) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            Column(
                modifier =
                    Modifier
                        .widthIn(max = Scale.form)
                        .fillMaxWidth()
                        .imePadding()
                        .verticalScroll(rememberScrollState())
                        .padding(horizontal = Scale.gap, vertical = Scale.sm),
                verticalArrangement = Arrangement.spacedBy(Scale.field),
            ) {
                AuthHeader(compact, onPreferences)
                SignInForm(model, state, reason)
            }
        }
    }
}

/** The companion pane on unfolded and wide windows: the brand mark and three short points about the job book. */
@Composable
internal fun AuthCompanion() {
    val points = listOf(R.string.auth_panel_point_shifts, R.string.auth_panel_point_roles, R.string.auth_panel_point_languages)
    Column(
        modifier = Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(Scale.section),
        verticalArrangement = Arrangement.spacedBy(Scale.gap, Alignment.CenterVertically),
    ) {
        Image(painterResource(R.drawable.brand_symbol), null, Modifier.size(Scale.badge))
        Text(
            text = stringResource(R.string.auth_panel_heading),
            style = MaterialTheme.typography.headlineSmall,
            color = MaterialTheme.colorScheme.onSurface,
        )
        points.forEach { point ->
            Text(stringResource(point), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

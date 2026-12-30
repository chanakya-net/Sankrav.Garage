package com.sankrav.garage.features.photos

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.R
import com.sankrav.garage.core.damage.DamageDetector
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.theme.Scale

/** Ovals are part of the picture itself. Only a photo that was not checked needs a word about it. */
@Composable
internal fun DamageStatus(
    damage: DamageDetector,
    kind: Kind,
) {
    val text =
        when {
            kind == Kind.FuelGauge -> {
                return
            }

            !damage.covers(kind.name) -> {
                stringResource(R.string.damage_skipped, stringResource(Kind.Damage.label), stringResource(Kind.Outside.label))
            }

            !damage.supported -> {
                stringResource(R.string.damage_unsupported)
            }

            else -> {
                return
            }
        }
    Text(
        text,
        Modifier.fillMaxWidth().padding(horizontal = Scale.gap, vertical = Scale.xs).testTag("damage-status"),
        textAlign = TextAlign.Center,
        style = MaterialTheme.typography.bodyMedium,
    )
}

/** Shows that a photo is still being looked at, while the camera and the gallery stay usable. */
@Composable
internal fun DamageProgress(task: PhotoTask) {
    val checking by task.review.checking.collectAsStateWithLifecycle()
    val local by task.local.collectAsStateWithLifecycle(emptyList())
    Checking(local, checking)
}

/** The photos being [checked] can belong to any job, so only those of the open one count. */
@Composable
internal fun Checking(
    local: List<OutboxItem>,
    checked: Set<String>,
) {
    if (local.none { it.id in checked }) return
    Text(stringResource(R.string.damage_checking), style = MaterialTheme.typography.bodyMedium)
    LinearProgressIndicator(Modifier.fillMaxWidth())
}

package com.sankrav.garage.core.ui

import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.collapse
import androidx.compose.ui.semantics.expand
import androidx.compose.ui.semantics.semantics

internal fun Modifier.disclosure(
    expanded: Boolean,
    toggle: () -> Unit,
): Modifier =
    semantics {
        val action = {
            toggle()
            true
        }
        if (expanded) collapse(action = action) else expand(action = action)
    }

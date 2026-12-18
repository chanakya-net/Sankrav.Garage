package com.sankrav.garage.features.alerts

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import com.sankrav.garage.core.notifications.AlertTap

/**
 * A notification tap waiting for its workspace. It lives above the activity, so rotation and fold changes keep it, and
 * in saved state, so it survives process death until the shell takes it. It is taken once; a second offer replaces it.
 * Only random ids are kept, never job details.
 */
internal class AlertTaps(
    private val handle: SavedStateHandle,
) : ViewModel() {
    var pending: AlertTap? by mutableStateOf(restored())
        private set

    fun offer(tap: AlertTap?) {
        if (tap == null) return
        pending = tap
        handle[KEY_BINDING] = tap.bindingId
        handle[KEY_ALERT] = tap.alertId
    }

    /** Hands the waiting tap over exactly once. */
    fun take(): AlertTap? {
        val tap = pending ?: return null
        pending = null
        handle.remove<String>(KEY_BINDING)
        handle.remove<String>(KEY_ALERT)
        return tap
    }

    private fun restored(): AlertTap? {
        val binding = handle.get<String>(KEY_BINDING) ?: return null
        val alert = handle.get<String>(KEY_ALERT) ?: return null
        return AlertTap(binding, alert)
    }

    private companion object {
        const val KEY_BINDING = "alertTap.binding"
        const val KEY_ALERT = "alertTap.alert"
    }
}

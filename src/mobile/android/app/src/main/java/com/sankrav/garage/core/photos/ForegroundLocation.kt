package com.sankrav.garage.core.photos

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.location.Location
import android.location.LocationListener
import android.location.LocationManager
import android.os.Looper
import android.os.SystemClock
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull

/** Age is monotonic. An inaccurate device estimate must not invalidate an otherwise usable photo. */
internal data class TimedFix(
    val point: Coordinates,
    val elapsedMs: Long,
) {
    fun fresh(now: Long) = now - elapsedMs in 0L..60_000L
}

internal fun selectFix(
    now: Long,
    first: TimedFix?,
    second: TimedFix?,
): TimedFix? = listOfNotNull(first, second).filter { it.fresh(now) }.maxByOrNull { it.elapsedMs }

/** The listener only runs while the photo pane is started. Captures hold their own time-bounded snapshots. */
internal class ForegroundLocation(
    private val app: Context,
    private val servicesOn: () -> Boolean = { app.getSystemService(LocationManager::class.java)?.isLocationEnabled == true },
) {
    private val service get() = app.getSystemService(LocationManager::class.java)
    private val latest = MutableStateFlow<TimedFix?>(null)
    private var listener: LocationListener? = null

    fun start() {
        stop()
        val manager = service ?: return
        if (app.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) != PackageManager.PERMISSION_GRANTED) return
        val observer =
            object : LocationListener {
                override fun onLocationChanged(location: Location) {
                    if (listener === this) receive(location)
                }
            }
        listener = observer
        val providers = listOf(LocationManager.FUSED_PROVIDER, LocationManager.NETWORK_PROVIDER, LocationManager.GPS_PROVIDER)
        for (provider in providers) {
            try {
                // A provider that is off now still registers. Switching location services on from Quick Settings
                // neither stops nor starts the pane, and the listener must then receive the first fix.
                manager.requestLocationUpdates(provider, 2000L, 0f, observer, Looper.getMainLooper())
                manager.getLastKnownLocation(provider)?.let(::receive)
            } catch (_: SecurityException) {
                // Approximate-only permission can exclude individual providers. Keep the others.
            } catch (_: IllegalArgumentException) {
                // This phone has no such provider.
            }
        }
    }

    private fun receive(location: Location) {
        if (location.latitude !in -90.0..90.0 || location.longitude !in -180.0..180.0) return
        val accuracy = location.accuracy.toDouble().takeIf { location.hasAccuracy() && it in 0.0..100_000.0 }
        val point = Coordinates(location.latitude, location.longitude, accuracy)
        val fix = TimedFix(point, location.elapsedRealtimeMillis)
        latest.value = selectFix(SystemClock.elapsedRealtime(), latest.value, fix)
    }

    fun stop() {
        val active = listener
        listener = null
        if (active != null) service?.removeUpdates(active)
        latest.value = null
    }

    fun snapshot(): TimedFix? = latest.value?.takeIf { it.fresh(SystemClock.elapsedRealtime()) }

    /** Device location services, separate from the app's permission. Off means no fix can arrive. */
    fun enabled(): Boolean = servicesOn()

    /**
     * Freeze at shutter/pick, before a category dialog or a multi-image batch consumes the ten-second window.
     * A picker callback can precede ON_START. A still-fresh pre-picker fix works immediately, otherwise the
     * same bounded wait observes the restarted listener without requesting any background location.
     */
    fun capture(
        scope: CoroutineScope,
        warm: TimedFix? = null,
    ): Deferred<Coordinates?>? {
        if (app.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) != PackageManager.PERMISSION_GRANTED) return null
        // With location services off no fix can arrive. Never hold the shutter for the full window.
        if (!servicesOn()) return null
        return scope.async(start = CoroutineStart.UNDISPATCHED) {
            val ready = selectFix(SystemClock.elapsedRealtime(), snapshot(), warm)
            ready?.point ?: withTimeoutOrNull(10_000L) {
                latest.first { it?.fresh(SystemClock.elapsedRealtime()) == true }?.point
            }
        }
    }
}

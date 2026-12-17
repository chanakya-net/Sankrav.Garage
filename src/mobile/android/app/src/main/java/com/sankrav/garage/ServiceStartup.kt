package com.sankrav.garage

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/**
 * Runs process startup once, in the services' own scope, so a destroyed Activity cannot abandon it. Journal recovery
 * failing never prevents session restore. A start that failed runs again on the next [start]; one that is running or
 * finished is shared.
 */
internal class ServiceStartup(
    private val scope: CoroutineScope,
    private val recover: suspend () -> Unit,
    private val restore: suspend () -> Unit,
) {
    @Volatile
    private var finished = false
    private var running: Job? = null

    suspend fun start() {
        val task =
            synchronized(this) {
                if (finished) return
                running?.takeIf { it.isActive } ?: scope.launch { finished = run() }.also { running = it }
            }
        task.join()
    }

    private suspend fun run(): Boolean {
        // Interrupted journal records stay Sending until a later start recovers them; they never block sign-in.
        attempt(recover)
        return attempt(restore)
    }

    private suspend fun attempt(step: suspend () -> Unit): Boolean =
        try {
            step()
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            false
        }
}

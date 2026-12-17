package com.sankrav.garage

import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

internal class ServiceStartupTest {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val restores = AtomicInteger()

    private fun withScope(block: suspend () -> Unit) =
        runBlocking {
            try {
                withTimeout(5_000) { block() }
            } finally {
                scope.cancel()
            }
        }

    @Test
    fun journalFailureStillRestoresTheSession() =
        withScope {
            val startup = ServiceStartup(scope, recover = { throw StorageFailure() }, restore = { restores.incrementAndGet() })
            startup.start()
            assertEquals(1, restores.get())
        }

    @Test
    fun failedStartRunsAgainAndFinishedStartDoesNot() =
        withScope {
            val startup =
                ServiceStartup(scope, recover = {}, restore = {
                    if (restores.incrementAndGet() == 1) error("first launch failed")
                })
            startup.start()
            startup.start()
            startup.start()
            assertEquals(2, restores.get())
        }

    @Test
    fun cancelledCallerDoesNotStopStartup() =
        withScope {
            val entered = CompletableDeferred<Unit>()
            val gate = CompletableDeferred<Unit>()
            val startup =
                ServiceStartup(scope, recover = {}, restore = {
                    entered.complete(Unit)
                    gate.await()
                    restores.incrementAndGet()
                })
            val caller = scope.launch { startup.start() }
            entered.await()
            caller.cancelAndJoin()
            gate.complete(Unit)
            startup.start()
            assertEquals(1, restores.get())
        }
}

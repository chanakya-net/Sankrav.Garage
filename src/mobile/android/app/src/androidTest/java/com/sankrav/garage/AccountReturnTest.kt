package com.sankrav.garage

import androidx.test.platform.app.InstrumentationRegistry
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.storage.AndroidSecretStore
import com.sankrav.garage.core.storage.SecretStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

/** Exercise real Android Keystore, including a fresh service graph reading the prior process's files. */
internal class AccountReturnTest {
    private val attempt = "a".repeat(43)
    private val code = "b".repeat(43)
    private val host = "garage.example.in"
    private val url = "https://$host/app-sign-in?attempt=$attempt"
    private val link = "https://$host/app-return/android#$code"
    private val app = InstrumentationRegistry.getInstrumentation().targetContext

    @Test
    fun cancelledAndUnsolicitedLinksAreIgnoredAndAColdDuplicateCompletesOnlyOnce() {
        FakeGarage { _, path ->
            when (path) {
                "/api/identity/app/start" -> 200 to start()
                "/api/identity/app/complete" -> 200 to signedIn()
                else -> null
            }
        }.use { server ->
            val before = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            val after = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            try {
                runBlocking {
                    val api = GarageApi(server.baseUrl, "test")
                    val initial = SessionCoordinator(api, vault(), before)
                    initial.restore()
                    val auth = AuthRepository(api, initial, vault(), host, before)
                    assertNull(auth.complete(code))
                    assertTrue(server.requests.isEmpty())
                    assertEquals(url, auth.start(false))
                    auth.cancel()
                    assertNull(auth.complete(code))
                    auth.start(false)
                    before.cancel()

                    val restored = SessionCoordinator(api, vault(), after)
                    restored.restore()
                    val cold = AuthRepository(api, restored, vault(), host, after)
                    val result = List(2) { async { cold.complete(requireNotNull(cold.code(link))) } }.awaitAll()
                    assertEquals(listOf("signed-in"), result.filterNotNull())
                    assertTrue(restored.state.value is SessionState.NeedsWorkshopSetup)
                    assertNull(vault().read(AuthRepository.PENDING))
                    assertEquals(1, server.requests.count { it == "POST /api/identity/app/complete" })
                }
            } finally {
                before.cancel()
                after.cancel()
                app.noBackupFilesDir
                    .listFiles()
                    ?.filter { it.name.startsWith(PREFIX) }
                    ?.forEach { it.delete() }
            }
        }
    }

    private fun vault() =
        object : SecretStore {
            val delegate = AndroidSecretStore(app)

            override suspend fun read(name: String) = delegate.read(PREFIX + name)

            override suspend fun write(
                name: String,
                value: String,
            ) = delegate.write(PREFIX + name, value)
        }

    private fun start() =
        """{"attempt":"$attempt","signInUrl":"$url","expiresAt":"${Instant.now().plusSeconds(300)}",
        "accountPortal":"https://accounts.example.in"}"""

    private fun signedIn(): String {
        val now = Instant.now()
        return """{"outcome":"signed-in","session":{"accessToken":"a","refreshToken":"r","expiresAt":"${now.plusSeconds(900)}",
            "refreshTokenExpiresAt":"${now.plusSeconds(1200)}","sessionId":"s","user":{"id":"u","displayName":"Asha"}}}"""
    }

    private companion object {
        const val PREFIX = "return-test-"
    }
}

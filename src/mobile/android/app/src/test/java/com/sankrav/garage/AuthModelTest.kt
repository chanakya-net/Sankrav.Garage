package com.sankrav.garage

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.LockReason
import com.sankrav.garage.core.auth.RememberedSession
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.auth.AuthModel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test
import java.security.MessageDigest
import java.time.Clock
import java.time.Instant
import java.time.ZoneOffset
import java.util.Base64
import java.util.UUID

@OptIn(ExperimentalCoroutinesApi::class)
internal class AuthModelTest {
    private val host = "garage.example.in"
    private val attempt = "a".repeat(43)
    private val code = "b".repeat(43)
    private val url = "https://$host/app-sign-in?attempt=$attempt"
    private val link = "https://$host/app-return/android#$code"
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val store = FakeSecretStore()
    private lateinit var api: GarageApi
    private lateinit var session: SessionCoordinator
    private lateinit var routes: PathRoutes
    private val now = Instant.now()
    private var signIn = url
    private var outcome = "signed-in"
    private var offline = false

    @Before
    fun setUp() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
        routes =
            PathRoutes { request ->
                when (route(request)) {
                    "GET /api/identity/bootstrap" -> {
                        json(200, """{"accountPortal":"https://accounts.example.in"}""")
                    }

                    START -> {
                        json(
                            200,
                            """{"attempt":"$attempt","signInUrl":"$signIn","expiresAt":"${now.plusSeconds(300)}",
                    "accountPortal":"https://accounts.example.in"}""",
                        )
                    }

                    COMPLETE -> {
                        val data = sessionJson("a1", "r1", "s1").dropLast(1) + ""","signOutToken":"revoke-only"}"""
                        json(200, """{"outcome":"$outcome","session":$data}""")
                    }

                    "POST /api/auth/refresh" -> {
                        if (offline) {
                            json(503, """{"code":"Identity.Unavailable"}""").newBuilder().addHeader("Retry-After", "0").build()
                        } else {
                            json(403, """{"code":"second-factor-needed"}""")
                        }
                    }

                    "GET /api/auth/me" -> {
                        json(200, sessionJson("a1", "r1", "s1"))
                    }

                    SIGN_OUT -> {
                        if (offline) json(503, "{}") else json(200, """{"centralSignOut":"pending"}""")
                    }

                    else -> {
                        null
                    }
                }
            }
        server.dispatcher = routes
        server.start()
        api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, store, scope)
    }

    @After
    fun tearDown() {
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    private fun repository(time: Instant = now) = AuthRepository(api, session, store, host, scope, Clock.fixed(time, ZoneOffset.UTC))

    @Test
    fun coldReturnRestoresVerifierAndRacingDuplicatesMakeOneExchange() =
        runTest {
            session.restore()
            assertEquals(url, repository().start(false))
            assertTrue(store.values.containsKey(AuthRepository.PENDING))
            session = SessionCoordinator(api, store, scope)
            session.restore()
            val auth = repository()
            val results = List(2) { async { auth.complete(requireNotNull(auth.code(link))) } }.awaitAll()
            assertEquals(listOf("signed-in"), results.filterNotNull())
            assertEquals(1, routes.count(COMPLETE))
            assertTrue(session.state.value is SessionState.Active)
            assertTrue(session.remembered)
            assertFalse(store.values.containsKey(AuthRepository.PENDING))
            val start = routes.requests.first()
            val complete = routes.requests.last()
            val verifier = complete.field("verifier")
            val digest = MessageDigest.getInstance("SHA-256").digest(verifier.encodeToByteArray())
            assertEquals(32, Base64.getUrlDecoder().decode(verifier).size)
            assertEquals(Base64.getUrlEncoder().withoutPadding().encodeToString(digest), start.field("challenge"))
            assertEquals("android", start.field("channel"))
            assertEquals("false", start.field("forceFresh"))
            assertEquals(UUID.fromString(start.field("installationId")).toString(), complete.field("installationId"))
            assertEquals(code, complete.field("returnCode"))
            assertNull(start.headers["Authorization"])
            assertNull(complete.headers["Authorization"])
        }

    @Test
    fun unsolicitedExpiredAndCancelledLinksDoNotExchange() =
        runTest {
            session.restore()
            val auth = repository()
            assertNull(auth.complete(code))
            assertEquals(0, routes.requests.size)
            auth.start(false)
            auth.cancel()
            assertNull(auth.complete(code))
            auth.start(false)
            assertNull(repository(now.plusSeconds(301)).complete(code))
            assertFalse(store.values.containsKey(AuthRepository.PENDING))
            assertEquals(0, routes.count(COMPLETE))
        }

    @Test
    fun acceptsOnlyTheConfiguredHttpsOriginPathAndRawFragment() =
        runTest {
            val auth = repository()
            assertEquals(code, auth.code(link))
            for (invalid in listOf("http://$host", "https://$host@evil.example.in", "https://$host:8443", "https://$host.evil")) {
                assertNull(auth.code(link.replace("https://$host", invalid)))
            }
            assertNull(auth.code(link.replace("#", "?code=")))
            assertNull(auth.code(link.replace("#", "#%20")))
            assertNull(auth.code(link.replace("android", "ios")))
            signIn = url.replace(host, "other.example.in")
            try {
                auth.start(false)
                fail("An untrusted tab address must not launch")
            } catch (_: ProtocolFailure) {
                assertFalse(store.values.containsKey(AuthRepository.PENDING))
            }
        }

    @Test
    fun sharedPhoneForcesFreshAuthenticationAndNeverRemembersCredentials() =
        runTest {
            session.restore()
            val auth = repository()
            auth.shared(true)
            repository().start(false)
            assertEquals("true", routes.requests.single().field("forceFresh"))
            assertEquals("true", routes.requests.single().field("sharedDevice"))
            auth.complete(code)
            assertFalse(session.remembered)
            assertFalse(store.values.containsKey(RememberedSession.CREDENTIAL))
        }

    @Test
    fun offlineLogoutRemovesCredentialsAndRetriesWithOnlyTheRevocationCapability() =
        runTest {
            session.restore()
            val auth = repository()
            auth.start(false)
            auth.complete(code)
            offline = true
            session.signOut()
            assertTrue(session.state.value is SessionState.SignedOut)
            assertTrue(session.pendingLogout.value)
            assertFalse(store.values.containsKey(RememberedSession.CREDENTIAL))
            pollUntil { routes.count(SIGN_OUT) == 1 }
            assertTrue(store.values.values.any { it.contains("revoke-only") })
            offline = false
            assertTrue(session.signOuts.drain())
            assertEquals(2, routes.count(SIGN_OUT))
            val retry = routes.requests.last()
            assertNull(retry.headers["Authorization"])
            assertEquals("revoke-only", retry.field("signOutToken"))
            assertFalse(store.values.values.any { it.contains("revoke-only") })
        }

    @Test
    fun refusalsNeverInstallAnAttachedSession() =
        runTest {
            session.restore()
            val model = AuthModel(repository())
            val messages =
                mapOf(
                    "email-needed" to R.string.sso_email,
                    "second-factor-needed" to R.string.sso_second,
                    "access-denied" to R.string.sso_denied,
                    "unavailable" to R.string.sso_unavailable,
                    "restart" to R.string.sso_restart,
                )
            for ((name, message) in messages) {
                outcome = name
                model.start()
                assertEquals(url, model.browser.first())
                model.receive(link)
                pollUntil { model.state.value.message == message }
                assertTrue(session.state.value is SessionState.SignedOut)
            }
        }

    @Test
    fun outageAndOwnerRefusalKeepTheOriginalWorkshopAndRefreshToken() =
        runTest {
            session.restore()
            val auth = repository()
            auth.start(false)
            auth.complete(code)
            val original = store.read(RememberedSession.CREDENTIAL)
            offline = true
            for (status in listOf(503, 403)) {
                try {
                    session.selectWorkshop(WORKSHOP_B)
                    fail("Expected an unserved switch")
                } catch (failure: ApiFailure) {
                    assertEquals(status, failure.status)
                    if (status == 403) assertEquals("second-factor-needed", failure.code)
                }
                assertEquals(original, store.read(RememberedSession.CREDENTIAL))
                assertEquals(WORKSHOP_A, (session.state.value as SessionState.Active).workspace.workshop.workshopId)
                if (offline) {
                    assertTrue(session.paused.value != null)
                    offline = false
                    auth.resume()
                    assertNull(session.paused.value)
                }
            }
            assertEquals(1, routes.count("GET /api/auth/me"))
            assertEquals(0, routes.count(SIGN_OUT))
        }

    @Test
    fun portalBeforeSignInUsesBootstrapAndDoesNotStartAnAttempt() =
        runTest {
            assertEquals("https://accounts.example.in", repository().portal())
            assertEquals("https://accounts.example.in", repository().portal())
            assertEquals("GET /api/identity/bootstrap", route(routes.requests.single()))
        }

    @Test
    fun ownerReauthenticationDoesNotEnableSharedDeviceMode() =
        runTest {
            session.restore()
            repository().start(true)
            assertEquals("true", routes.requests.single().field("forceFresh"))
            assertEquals("false", routes.requests.single().field("sharedDevice"))
        }

    @Test
    fun coldSharedOwnerReturnUsesThePendingAttemptEvenThoughTheOldFamilyIsGone() =
        runTest {
            session.restore()
            val auth = repository()
            var cleared = 0
            var prepared = 0
            session.register(
                object : SessionParticipant {
                    override suspend fun clearAccount(userId: String) {
                        cleared++
                    }

                    override suspend fun prepareSharedLogin() {
                        prepared++
                    }
                },
            )
            auth.shared(true)
            assertEquals(1, cleared)
            auth.start(false)
            auth.complete(code)
            assertEquals(1, prepared)
            auth.start(true)
            session = SessionCoordinator(api, store, scope)
            session.restore()
            assertNull(session.loginId)
            assertEquals("signed-in", repository().complete(code))
            assertFalse(session.remembered)
        }

    @Test
    fun retryAfterFailedLocalSignOutSchedulesTheRestoredRevocation() =
        runTest {
            var scheduled = 0
            session = SessionCoordinator(api, store, scope, scheduleSignOut = { scheduled++ })
            session.restore()
            val auth = repository()
            auth.start(false)
            auth.complete(code)
            store.failWrites = true
            session.signOut()
            assertEquals(LockReason.LogoutIncomplete, (session.state.value as SessionState.Locked).reason)
            store.failWrites = false
            session.retry()
            assertTrue(session.state.value is SessionState.SignedOut)
            assertEquals(1, scheduled)
        }

    @Test
    fun temporaryPdfAndStorageFailuresNeverPauseTheAccount() =
        runTest {
            session.restore()
            repository().start(false)
            repository().complete(code)
            val epoch = (session.state.value as SessionState.Active).workspace.epoch
            for (problem in listOf("Document.PdfNotReady", "Photo.StorageUnavailable")) {
                try {
                    session.read<Unit>(epoch) { throw ApiFailure(503, problem) }
                } catch (failure: ApiFailure) {
                    assertEquals(problem, failure.code)
                }
                assertNull(session.paused.value)
            }
        }

    @Test
    fun pendingLogoutIsDrainedBeforeFreshLoginEvenAfterAProcessRestart() =
        runBlocking {
            session.signOuts.enqueue("old-login")
            session = SessionCoordinator(api, store, scope)
            session.restore()
            repository().start(false)
            assertEquals(listOf(SIGN_OUT, START), routes.requests.map(::route))
            assertEquals("true", routes.requests.last().field("forceFresh"))
            assertEquals("false", routes.requests.last().field("sharedDevice"))
            session = SessionCoordinator(api, store, scope)
            session.restore()
            repository().start(false)
            assertEquals("true", routes.requests.last().field("forceFresh"))
            repository().complete(code)
            repository().start(false)
            assertEquals("false", routes.requests.last().field("forceFresh"))
        }

    private fun RecordedRequest.field(key: String) =
        garageJson
            .parseToJsonElement(requireNotNull(body).utf8())
            .jsonObject
            .getValue(key)
            .jsonPrimitive.content

    companion object {
        private const val START = "POST /api/identity/app/start"
        private const val COMPLETE = "POST /api/identity/app/complete"
        private const val SIGN_OUT = "POST /api/auth/sign-out"
    }
}

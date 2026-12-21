package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.workshop.WorkshopModel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.time.Clock
import java.time.Instant
import java.time.ZoneOffset
import java.util.UUID

@OptIn(ExperimentalCoroutinesApi::class)
internal class GuidedOwnerTest {
    private val host = "garage.example.in"
    private val attempt = "a".repeat(43)
    private val url = "https://$host/app-sign-in?attempt=$attempt"
    private val link = "https://$host/app-return/android#" + "b".repeat(43)
    private val store = FakeSecretStore()
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private lateinit var session: SessionCoordinator
    private lateinit var api: GarageApi
    private lateinit var auth: AuthModel
    private lateinit var workshops: WorkshopModel
    private lateinit var routes: PathRoutes
    private var outcome = "signed-in"
    private var user = USER
    private var verified = true
    private var switch = false
    private var refuseOwner = false
    private val current = workshopJson(WORKSHOP_A, MEMBER_A)
    private val desired = workshopJson(WORKSHOP_B, MEMBER_B, "Owner")

    @Before
    fun setup() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
        routes =
            PathRoutes { request ->
                when (route(request)) {
                    START -> {
                        json(
                            200,
                            """{"attempt":"$attempt","signInUrl":"$url","expiresAt":"${Instant.now().plusSeconds(300)}",
                    "accountPortal":"https://accounts.example.in"}""",
                        )
                    }

                    COMPLETE -> {
                        json(200, """{"outcome":"$outcome","userId":"$USER","session":${proof("strong", verified)}}""")
                    }

                    CREATE -> {
                        if (refuseOwner) return@PathRoutes json(403, """{"code":"second-factor-needed"}""")
                        json(
                            201,
                            """{"workshop":{"id":"$WORKSHOP_A","name":"Apex","phone":"123","address":"Pune",
                    "timeZone":"Asia/Kolkata","documentLanguage":"en-IN","createdAt":"2026-12-17T10:00:00Z","jobAgeingDays":7},
                    "session":${sessionJson("a3","r3","s3")}}""",
                        )
                    }

                    REFRESH -> {
                        if (refuseOwner) return@PathRoutes json(403, """{"code":"second-factor-needed"}""")
                        json(200, proof("target", true, desired))
                    }

                    else -> {
                        null
                    }
                }
            }
        server.dispatcher = routes
        server.start()
        api = GarageApi(server.url("/api/").toString(), "test")
        newGraph()
    }

    private fun newGraph() {
        session = SessionCoordinator(api, store, scope)
        auth = AuthModel(AuthRepository(api, session, store, host, scope))
        workshops = WorkshopModel(WorkshopRepository(api, session, store), session, SavedStateHandle(), verifyOwner = auth::verifyOwner)
    }

    @After
    fun close() {
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    private fun proof(
        id: String,
        strong: Boolean,
        target: String = current,
    ): String {
        val now = Instant.now()
        val active = if (switch) target else "null"
        val memberships = if (switch) "$current,$desired" else ""
        return """{"accessToken":"a$id","refreshToken":"r$id","expiresAt":"${now.plusSeconds(900)}",
            "refreshTokenExpiresAt":"${now.plusSeconds(12000)}","sessionId":"$id","user":{"id":"$user","displayName":"Asha"},
            "activeWorkshop":$active,"workshops":[$memberships],"ownerVerified":$strong}"""
    }

    private suspend fun beginSetup(
        shared: Boolean = false,
        locallyStrong: Boolean = false,
    ): String {
        if (shared) store.write(AuthRepository.SHARED, "true")
        session.install(garageJson.decodeFromString<AuthSessionResponse>(proof("weak", locallyStrong)), false)
        val epoch = (session.state.value as SessionState.NeedsWorkshopSetup).epoch
        workshops.form.name = "Apex"
        workshops.form.phone = "123"
        workshops.form.address = "Pune"
        workshops.create(epoch)
        assertEquals(url, withTimeout(5_000) { auth.browser.first() })
        val start = routes.requests.single { route(it) == START }
        assertEquals("true", start.field("requireMfa"))
        assertEquals(shared.toString(), start.field("forceFresh"))
        assertEquals(shared.toString(), start.field("sharedDevice"))
        val draft = garageJson.parseToJsonElement(requireNotNull(store.read(WorkshopRepository.OWNER_DRAFT))).jsonObject
        return draft
            .getValue("request")
            .jsonObject
            .getValue("requestKey")
            .jsonPrimitive.content
    }

    @Test
    fun oneTapCreatesOnceAfterColdVerifiedReturnWithTheSameKey() =
        runBlocking {
            val key = beginSetup(shared = true)
            newGraph()
            session.restore()
            auth.receive(link)
            auth.receive(link)
            pollUntil { session.ownerVerified }
            workshops.reset()
            pollUntil { session.state.value is SessionState.Active }
            workshops.reset()
            auth.receive(link)
            assertEquals(1, routes.count(COMPLETE))
            assertEquals(1, routes.count(CREATE))
            assertEquals(key, routes.requests.single { route(it) == CREATE }.field("requestKey"))
            assertFalse(session.remembered)
            assertNull(store.read(WorkshopRepository.OWNER_DRAFT))
        }

    @Test
    fun cancelledOwnerChallengePreservesAnEditableDraftAndNeverSubmits() =
        runBlocking {
            beginSetup()
            auth.cancel()
            pollUntil { !auth.state.value.busy }
            workshops.reset()
            pollUntil { !workshops.state.value.busy }
            assertEquals("Apex", workshops.form.name)
            assertFalse(workshops.state.value.frozen)
            assertNull(store.read(AuthRepository.PENDING))
            assertEquals(0, routes.count(CREATE))
            assertEquals(1, routes.count(START))
        }

    @Test
    fun ownerAccountMismatchCannotReplaceTheExistingSessionOrSubmit() =
        runBlocking {
            beginSetup()
            user = UUID.randomUUID().toString()
            auth.receive(link)
            pollUntil { auth.state.value.message == R.string.sso_denied }
            assertEquals("weak", session.loginId)
            assertEquals(USER, session.userId)
            assertEquals(0, routes.count(CREATE))
            assertEquals(1, routes.count(START))
        }

    @Test
    fun refusedChallengeNeverStartsASecondChallenge() =
        runBlocking {
            beginSetup()
            outcome = "second-factor-needed"
            auth.receive(link)
            pollUntil { auth.state.value.message == R.string.sso_second }
            assertEquals("weak", session.loginId)
            assertEquals(1, routes.count(START))
            assertEquals(0, routes.count(CREATE))
        }

    @Test
    fun ordinarySignInAutomaticallyRequestsOwnerProofOnlyOnce() =
        runBlocking {
            session.restore()
            outcome = "second-factor-needed"
            auth.start()
            withTimeout(5_000) { auth.browser.first() }
            assertEquals("false", routes.requests.single().field("requireMfa"))
            auth.receive(link)
            withTimeout(5_000) { auth.browser.first() }
            assertEquals("true", routes.requests.last().field("requireMfa"))
            assertEquals("false", routes.requests.last().field("forceFresh"))
            pollUntil { !auth.state.value.busy }
            auth.receive(link)
            pollUntil { !auth.state.value.busy }
            assertEquals(1, routes.count(COMPLETE))
            auth.receive(link.substringBefore('#') + "#" + "c".repeat(43))
            pollUntil { auth.state.value.message == R.string.sso_second }
            assertEquals(2, routes.count(START))
            assertEquals(0, routes.count(CREATE))
        }

    @Test
    fun previousWorkshopSurvivesCancellationAndOwnerSelectionResumesOnce() =
        runBlocking {
            switch = true
            session.install(garageJson.decodeFromString<AuthSessionResponse>(proof("weak", false)), false)
            workshops.select(WORKSHOP_B, WORKSHOP_A)
            withTimeout(5_000) { auth.browser.first() }
            auth.cancel()
            pollUntil { !auth.state.value.busy && !workshops.state.value.busy }
            assertEquals(WORKSHOP_A, (session.state.value as SessionState.Active).workspace.workshop.workshopId)
            assertEquals(0, routes.count(REFRESH))
            workshops.select(WORKSHOP_B, WORKSHOP_A)
            withTimeout(5_000) { auth.browser.first() }
            auth.receive(link)
            pollUntil { session.loginId == "strong" && !auth.state.value.busy }
            workshops.reset()
            pollUntil { session.loginId == "target" }
            workshops.reset()
            assertEquals(WORKSHOP_B, (session.state.value as SessionState.Active).workspace.workshop.workshopId)
            assertEquals(1, routes.count(REFRESH))
        }

    @Test
    fun weakOwnerProofDoesNotSubmitOrReplaceTheOldSession() =
        runBlocking {
            beginSetup()
            verified = false
            auth.receive(link)
            pollUntil { auth.state.value.message == R.string.sso_denied }
            assertEquals("weak", session.loginId)
            assertEquals(0, routes.count(CREATE))
            assertEquals(1, routes.count(START))
        }

    @Test
    fun changedInstallationCannotCompleteOrUseTheDraft() =
        runBlocking {
            beginSetup()
            store.write(AuthRepository.INSTALLATION, UUID.randomUUID().toString())
            auth.receive(link)
            pollUntil { !auth.state.value.busy }
            assertEquals(0, routes.count(COMPLETE))
            assertEquals(0, routes.count(CREATE))
            val workshop = WorkshopRepository(api, session, store)
            assertNull(workshop.ownerDraft((session.state.value as SessionState.NeedsWorkshopSetup).epoch))
        }

    @Test
    fun providerOutageKeepsTheDraftWithoutAttemptingWorkshopCreation() =
        runBlocking {
            beginSetup()
            outcome = "unavailable"
            auth.receive(link)
            pollUntil { auth.state.value.message == R.string.sso_unavailable }
            assertEquals(1, routes.count(START))
            assertEquals(0, routes.count(CREATE))
            workshops.reset()
            pollUntil { !workshops.state.value.busy }
            assertEquals("Apex", workshops.form.name)
            assertFalse(workshops.state.value.frozen)
        }

    @Test
    fun expiredVerificationKeepsTheDraftAndShowsAnExplicitRetry() =
        runBlocking {
            beginSetup()
            val clock = Clock.fixed(Instant.now().plusSeconds(301), ZoneOffset.UTC)
            val late = AuthModel(AuthRepository(api, session, store, host, scope, clock))
            late.receive(link)
            pollUntil { late.state.value.message == R.string.sso_owner_retry }
            workshops.reset()
            pollUntil { !workshops.state.value.busy }
            assertTrue(workshops.state.value.needsVerification)
            assertEquals("Apex", workshops.form.name)
            assertEquals(0, routes.count(COMPLETE))
            assertEquals(0, routes.count(CREATE))
        }

    @Test
    fun lostAssuranceBeforeResumeShowsRetryWithoutLaunchingAgain() =
        runBlocking {
            val key = beginSetup()
            pollUntil { !workshops.state.value.busy }
            val epoch = (session.state.value as SessionState.NeedsWorkshopSetup).epoch
            workshops.create(epoch, key)
            assertTrue(workshops.state.value.error != null)
            assertEquals("Apex", workshops.form.name)
            assertEquals(1, routes.count(START))
            assertEquals(0, routes.count(CREATE))
        }

    @Test
    fun newMembershipWinsOverDraftCreationOnVerifiedReturn() =
        runBlocking {
            beginSetup()
            switch = true
            auth.receive(link)
            pollUntil { session.state.value is SessionState.Active }
            workshops.reset()
            assertEquals("strong", session.loginId)
            assertNull(store.read(WorkshopRepository.OWNER_DRAFT))
            assertEquals(0, routes.count(CREATE))
            assertEquals(0, routes.count(REFRESH))
        }

    @Test
    fun duplicateTapAfterQueueingTheTabPreservesTheSameAttempt() =
        runBlocking {
            val key = beginSetup()
            val login = store.read(AuthRepository.PENDING)
            pollUntil { !workshops.state.value.busy }
            workshops.create((session.state.value as SessionState.NeedsWorkshopSetup).epoch)
            pollUntil { !workshops.state.value.busy }
            assertEquals(1, routes.count(START))
            assertEquals(login, store.read(AuthRepository.PENDING))
            assertTrue(requireNotNull(store.read(WorkshopRepository.OWNER_DRAFT)).contains(key))
        }

    @Test
    fun refusedLocallyStrongCreateGuidesOnceAndCannotLoopOnAnotherRefusal() =
        runBlocking {
            refuseOwner = true
            val key = beginSetup(locallyStrong = true)
            assertEquals(key, routes.requests.first { route(it) == CREATE }.field("requestKey"))
            auth.receive(link)
            pollUntil { session.loginId == "strong" && !auth.state.value.busy }
            workshops.reset()
            pollUntil { workshops.state.value.error != null }
            assertEquals(1, routes.count(START))
            assertEquals(2, routes.count(CREATE))
            assertEquals(key, routes.requests.last { route(it) == CREATE }.field("requestKey"))
            assertEquals("Apex", workshops.form.name)
            assertFalse(workshops.state.value.busy)
        }

    @Test
    fun refusedLocallyStrongSwitchGuidesAndResumes() =
        runBlocking {
            switch = true
            refuseOwner = true
            session.install(garageJson.decodeFromString<AuthSessionResponse>(proof("initial", true)), false)
            workshops.select(WORKSHOP_B, WORKSHOP_A)
            assertEquals(url, withTimeout(5_000) { auth.browser.first() })
            assertEquals(1, routes.count(REFRESH))
            refuseOwner = false
            auth.receive(link)
            pollUntil { session.loginId == "strong" && !auth.state.value.busy }
            workshops.reset()
            pollUntil { session.loginId == "target" }
            assertEquals(1, routes.count(START))
            assertEquals(2, routes.count(REFRESH))
        }

    @Test
    fun retryAfterTabOpenedReplacesTheAttemptEvenWithoutACloseCallback() =
        runBlocking {
            val key = beginSetup()
            val old = store.read(AuthRepository.PENDING)
            auth.tabOpened()
            pollUntil { !workshops.state.value.busy }
            workshops.create((session.state.value as SessionState.NeedsWorkshopSetup).epoch)
            assertEquals(url, withTimeout(5_000) { auth.browser.first() })
            assertEquals(2, routes.count(START))
            assertFalse(store.read(AuthRepository.PENDING) == old)
            assertTrue(requireNotNull(store.read(WorkshopRepository.OWNER_DRAFT)).contains(key))
            assertEquals(0, routes.count(CREATE))
        }

    @Test
    fun coldRetryBeforeExpiryUsesFreshVerifierAndPreservesTheActionKey() =
        runBlocking {
            val key = beginSetup()
            val old = store.read(AuthRepository.PENDING)
            newGraph()
            session.install(garageJson.decodeFromString<AuthSessionResponse>(proof("weak", false)), false)
            workshops.reset()
            pollUntil { !workshops.state.value.busy }
            workshops.create((session.state.value as SessionState.NeedsWorkshopSetup).epoch)
            assertEquals(url, withTimeout(5_000) { auth.browser.first() })
            assertEquals(2, routes.count(START))
            assertFalse(store.read(AuthRepository.PENDING) == old)
            assertTrue(requireNotNull(store.read(WorkshopRepository.OWNER_DRAFT)).contains(key))
        }

    private fun RecordedRequest.field(name: String): String =
        garageJson
            .parseToJsonElement(requireNotNull(body).utf8())
            .jsonObject
            .getValue(name)
            .jsonPrimitive.content

    private companion object {
        const val START = "POST /api/identity/app/start"
        const val COMPLETE = "POST /api/identity/app/complete"
        const val CREATE = "POST /api/workshops"
        const val REFRESH = "POST /api/auth/refresh"
    }
}

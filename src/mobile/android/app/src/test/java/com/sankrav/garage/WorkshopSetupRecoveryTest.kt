package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.RememberedSession
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.workshop.SetupOutcome
import com.sankrav.garage.features.workshop.WorkshopModel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.setMain
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import mockwebserver3.SocketEffect
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger

/** An uncertain setup checks membership first and keeps its original key for an explicit retry. */
@OptIn(ExperimentalCoroutinesApi::class)
internal class WorkshopSetupRecoveryTest {
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val store = FakeSecretStore()
    private lateinit var routes: PathRoutes
    private lateinit var api: GarageApi
    private lateinit var session: SessionCoordinator

    @Before
    fun setUp() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
    }

    @After
    fun tearDown() {
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    private fun start(handler: (RecordedRequest) -> MockResponse?) {
        routes = PathRoutes(handler)
        server.dispatcher = routes
        server.start()
        api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, store, scope)
        runBlocking { session.install(garageJson.decodeFromString<AuthSessionResponse>(setupSession("a1", "r1", "s1"))) }
    }

    private fun model(saved: SavedStateHandle = SavedStateHandle()) =
        WorkshopModel(WorkshopRepository(api, session, store), session, saved).apply {
            form.name = "Shree Ganesh Motors"
            form.phone = "98450 12345"
            form.address = "Hubballi"
        }

    private fun setupEpoch() = (session.state.value as SessionState.NeedsWorkshopSetup).epoch

    @Test
    fun serverErrorFreezesTheFormAndActivatesTheWorkshopThatWasCreated() {
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> json(500, """{"code":"Internal.Unexpected"}""")
                "GET /api/auth/me" -> json(200, me(workshopJson(WORKSHOP_A, MEMBER_A, "Owner")))
                "POST /api/auth/refresh" -> json(200, sessionJson("a2", "r2", "s2", workshopJson(WORKSHOP_A, MEMBER_A)))
                else -> null
            }
        }
        val model = model()
        model.create(setupEpoch())
        model.create(setupEpoch())
        pollUntil { (session.state.value as? SessionState.Active)?.workspace?.workshop?.workshopId == WORKSHOP_A }
        assertEquals(1, routes.count("POST /api/workshops"))
        assertEquals(1, routes.count("GET /api/auth/me"))
        assertTrue(
            routes.requests
                .single { route(it) == "POST /api/auth/refresh" }
                .body!!
                .utf8()
                .contains(WORKSHOP_A),
        )
    }

    @Test
    fun lostReplyOffersOnlyCheckAgainUntilAReloadShowsNoWorkshop() {
        val reloads = AtomicInteger()
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> MockResponse.Builder().onResponseStart(SocketEffect.ShutdownConnection).build()
                "GET /api/auth/me" -> if (reloads.incrementAndGet() == 1) json(502, "{}") else json(200, me())
                else -> null
            }
        }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.Unconfirmed }
        model.create(setupEpoch())
        assertEquals(1, routes.count("POST /api/workshops"))
        model.checkAgain(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.NotFound }
        model.create(setupEpoch())
        pollUntil { routes.count("POST /api/workshops") == 2 && !model.state.value.busy }
        assertEquals(1, postedKeys().distinct().size)
    }

    private fun postedKeys() =
        routes.requests.filter { route(it) == "POST /api/workshops" }.map {
            val body = garageJson.parseToJsonElement(it.body!!.utf8()).jsonObject
            UUID.fromString(body.getValue("requestKey").jsonPrimitive.content)
        }

    private fun success(status: Int): MockResponse {
        val sessionBody = sessionJson("a2", "r2", "s2", workshopJson(WORKSHOP_A, MEMBER_A, "Owner"), "Owner")
        return json(
            status,
            """
            {"workshop":{"id":"$WORKSHOP_A","name":"Shree Ganesh Motors","phone":"98450 12345","address":"Hubballi",
            "timeZone":"Asia/Kolkata","documentLanguage":"en-IN","createdAt":"2026-12-17T10:00:00Z","jobAgeingDays":7},
            "session":$sessionBody}
            """.trimIndent(),
        )
    }

    @Test
    fun lateFirstCreateReplaysAfterEmptyCheckSignOutAndRecreation() {
        val posts = AtomicInteger()
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> if (posts.incrementAndGet() == 1) json(504, "{}") else success(200)
                "GET /api/auth/me" -> json(200, me())
                else -> null
            }
        }
        val first = model()
        first.create(setupEpoch())
        pollUntil { first.state.value.outcome == SetupOutcome.NotFound }
        runBlocking {
            session.signOut()
            session = SessionCoordinator(api, store, scope)
            session.install(garageJson.decodeFromString<AuthSessionResponse>(setupSession("a3", "r3", "s3")))
        }
        val restarted = model()
        restarted.reset()
        pollUntil { restarted.state.value.outcome == SetupOutcome.Unconfirmed && !restarted.state.value.busy }
        assertEquals("Hubballi", restarted.form.address)
        restarted.checkAgain(setupEpoch())
        pollUntil { restarted.state.value.outcome == SetupOutcome.NotFound }
        assertTrue(restarted.state.value.retry)
        restarted.create(setupEpoch())
        pollUntil { session.state.value is SessionState.Active }
        val bodies = routes.requests.filter { route(it) == "POST /api/workshops" }.map { it.body!!.utf8() }
        assertEquals(bodies.first(), bodies.last())
        val keys = postedKeys()
        assertEquals(2, keys.size)
        assertEquals(keys.first(), keys.last())
        assertEquals(WORKSHOP_A, (session.state.value as SessionState.Active).workspace.workshop.workshopId)
        pollUntil { store.values.keys == setOf(RememberedSession.CREDENTIAL) }
    }

    @Test
    fun retryAfterAnEmptyCheckKeepsTheKeyAndAConflictReloadsMemberships() {
        val posts = AtomicInteger()
        val checks = AtomicInteger()
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> if (posts.incrementAndGet() == 1) json(504, "{}") else json(409, KEY_CONFLICT)
                "GET /api/auth/me" -> json(200, if (checks.incrementAndGet() == 1) me() else me(workshopJson(WORKSHOP_A, MEMBER_A)))
                "POST /api/auth/refresh" -> json(200, sessionJson("a2", "r2", "s2"))
                else -> null
            }
        }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.NotFound }
        assertTrue(model.state.value.retry)
        model.create(setupEpoch())
        pollUntil { session.state.value is SessionState.Active }
        assertEquals(2, postedKeys().size)
        assertEquals(1, postedKeys().distinct().size)
    }

    @Test
    fun anotherUserOnTheSamePhoneCannotSeeOrReuseThePendingSetup() {
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> json(504, "{}")
                "GET /api/auth/me" -> json(200, me())
                else -> null
            }
        }
        val first = model()
        first.create(setupEpoch())
        pollUntil { first.state.value.retry }
        val other = setupSession("a3", "r3", "s3").replace(USER, UUID.randomUUID().toString())
        runBlocking {
            session.signOut()
            session.install(garageJson.decodeFromString<AuthSessionResponse>(other))
        }
        val second = model()
        second.reset()
        pollUntil { !second.state.value.busy }
        assertEquals("", second.form.name)
        assertEquals(SetupOutcome.Editing, second.state.value.outcome)
        second.form.name = "A different workshop"
        second.form.phone = "98450 12345"
        second.form.address = "Bengaluru"
        second.create(setupEpoch())
        pollUntil { second.state.value.outcome == SetupOutcome.Unconfirmed }
        assertEquals(2, postedKeys().distinct().size)
    }

    @Test
    fun changedFormCannotReplaceAnUncertainRequest() {
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> json(504, "{}")
                "GET /api/auth/me" -> json(200, me())
                else -> null
            }
        }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.retry }
        model.form.name = "Different workshop"
        model.create(setupEpoch())
        pollUntil { !model.state.value.busy }
        assertEquals("Shree Ganesh Motors", model.form.name)
        assertEquals(1, postedKeys().size)
    }

    @Test
    fun confirmedConflictWithNoRemainingMembershipAllowsFreshSetup() {
        val posts = AtomicInteger()
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> if (posts.incrementAndGet() == 1) json(409, KEY_CONFLICT) else success(201)
                "GET /api/auth/me" -> json(200, me())
                else -> null
            }
        }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.NotFound }
        model.create(setupEpoch())
        pollUntil { session.state.value is SessionState.Active }
        assertNotEquals(postedKeys().first(), postedKeys().last())
    }

    @Test
    fun cannotSendWhenTheKeyCannotBePersisted() {
        start { request -> if (route(request) == "GET /api/auth/me") json(200, me()) else null }
        store.failWrites = true
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.NotFound }
        assertTrue(postedKeys().isEmpty())
    }

    @Test
    fun unconfirmedOutcomeSurvivesResetsAndRecreation() {
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> json(504, "{}")
                "GET /api/auth/me" -> json(503, """{"code":"Internal.Unexpected"}""")
                else -> null
            }
        }
        val saved = SavedStateHandle()
        val model = model(saved)
        model.create(setupEpoch())
        pollUntil { model.state.value.outcome == SetupOutcome.Unconfirmed }
        model.reset(signedOut = false)
        assertEquals(SetupOutcome.Unconfirmed, model.state.value.outcome)
        val recreated = model(saved)
        assertEquals(SetupOutcome.Unconfirmed, recreated.state.value.outcome)
        recreated.create(setupEpoch())
        assertEquals(1, routes.count("POST /api/workshops"))
    }

    @Test
    fun rateLimitHoldsCreateUntilRetryAfterAndDefiniteRefusalsStayEditable() {
        start { request ->
            when (route(request)) {
                "POST /api/workshops" -> {
                    MockResponse
                        .Builder()
                        .code(429)
                        .addHeader("Retry-After", "30")
                        .addHeader("Content-Type", "application/json")
                        .body("""{"code":"RateLimit.Exceeded"}""")
                        .build()
                }

                else -> {
                    null
                }
            }
        }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.error != null }
        assertEquals(SetupOutcome.Editing, model.state.value.outcome)
        assertTrue(
            model.state.value.cooldownUntil!!
                .isAfter(Instant.now().plusSeconds(20)),
        )
        model.create(setupEpoch())
        assertEquals(1, routes.count("POST /api/workshops"))
        assertEquals(0, routes.count("GET /api/auth/me"))
    }

    @Test
    fun restartRestoresMembershipsFromTheServerBeforeOfferingSetup() {
        start { request ->
            when (route(request)) {
                "POST /api/auth/refresh" -> json(200, setupSession("a2", "r2", "s2", workshopJson(WORKSHOP_A, MEMBER_A, "Owner")))
                "GET /api/auth/me" -> json(200, me(workshopJson(WORKSHOP_A, MEMBER_A, "Owner")))
                else -> null
            }
        }
        val restarted = SessionCoordinator(api, store, scope)
        runBlocking { restarted.restore() }
        val state = restarted.state.value
        assertTrue(state is SessionState.NeedsWorkshopSelection)
        assertEquals(listOf(WORKSHOP_A), (state as SessionState.NeedsWorkshopSelection).account.workshops.map { it.workshopId })
    }

    @Test
    fun ownerDraftSurvivesAColdSignInWithoutBecomingAnUncertainWrite() {
        start { json(403, """{"code":"second-factor-needed"}""") }
        val first = model()
        first.create(setupEpoch())
        pollUntil { first.state.value.error != null }
        session = SessionCoordinator(api, store, scope)
        runBlocking {
            session.install(garageJson.decodeFromString<AuthSessionResponse>(setupSession("a2", "r2", "s2")))
        }
        val restored = WorkshopModel(WorkshopRepository(api, session, store), session, SavedStateHandle())
        restored.reset()
        pollUntil { !restored.state.value.busy }
        assertEquals("Shree Ganesh Motors", restored.form.name)
        assertEquals("Hubballi", restored.form.address)
        assertEquals(SetupOutcome.Editing, restored.state.value.outcome)
        assertEquals(1, routes.count("POST /api/workshops"))
    }

    @Test
    fun unavailableProtectionLeavesSetupEditableAndDoesNotReadMemberships() {
        start { json(503, """{"code":"Identity.Unavailable"}""") }
        val model = model()
        model.create(setupEpoch())
        pollUntil { model.state.value.error != null }
        assertEquals(SetupOutcome.Editing, model.state.value.outcome)
        assertEquals(0, routes.count("GET /api/auth/me"))
        assertEquals("Hubballi", model.form.address)
        assertEquals(setOf(RememberedSession.CREDENTIAL), store.values.keys)
    }

    private fun iso(instant: Instant) = DateTimeFormatter.ISO_OFFSET_DATE_TIME.format(instant.atOffset(ZoneOffset.UTC))

    private fun user() = """{"id":"$USER","displayName":"Asha","email":"asha@example.test","emailVerified":true}"""

    private fun me(vararg workshops: String) = """{"user":${user()},"activeWorkshop":null,"workshops":[${workshops.joinToString(",")}]}"""

    /** A signed-in person with no active workshop: memberships as listed, none if empty. */
    private fun setupSession(
        access: String,
        refresh: String,
        sessionId: String,
        vararg workshops: String,
    ): String {
        val now = Instant.now()
        return """
            {"accessToken":"$access","refreshToken":"$refresh","expiresAt":"${iso(now.plusSeconds(900))}",
            "refreshTokenExpiresAt":"${iso(now.plusSeconds(1_209_600))}","sessionId":"$sessionId","user":${user()},
            "ownerVerified":true,"activeWorkshop":null,"workshops":[${workshops.joinToString(",")}]}
            """.trimIndent()
    }

    private companion object {
        const val KEY_CONFLICT = """{"code":"Workshop.RequestKeyReused"}"""
    }
}

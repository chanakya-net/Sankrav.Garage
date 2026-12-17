package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.auth.AuthStep
import com.sankrav.garage.features.auth.InvitationLinks
import com.sankrav.garage.features.auth.InvitationStatus
import com.sankrav.garage.theme.Appearance
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.setMain
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** M1: an invitation link that arrives while a sign-in or an acceptance is running is kept and opened once afterwards. */
@OptIn(ExperimentalCoroutinesApi::class)
internal class InvitationArrivalTest {
    private val first = "First_" + "a".repeat(80)
    private val second = "Second_" + "b".repeat(79)
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val release = CountDownLatch(1)
    private lateinit var routes: PathRoutes
    private lateinit var session: SessionCoordinator

    @Before
    fun setUp() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
    }

    @After
    fun tearDown() {
        release.countDown()
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    private fun link(token: String) = "https://garage.example.in/accept-invitation?token=$token"

    private fun model(handler: (RecordedRequest) -> MockResponse?): AuthModel {
        routes = PathRoutes(handler)
        server.dispatcher = routes
        server.start()
        val api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, FakeSecretStore(), scope)
        return AuthModel(AuthRepository(api, session), InvitationLinks("garage.example.in", ""), SavedStateHandle())
    }

    private fun held(response: MockResponse): MockResponse {
        release.await(5, TimeUnit.SECONDS)
        return response
    }

    private fun AuthModel.signInAsAsha() {
        form.email = "asha@example.test"
        form.password = "long-enough"
        signIn()
    }

    @Test
    fun linkDuringASuccessfulSignInOpensBeforeSetupOrTheJobBook() {
        val model = model { if (route(it) == "POST /api/auth/sign-in") held(json(200, sessionJson("a1", "r1", "s1"))) else null }
        model.signInAsAsha()
        model.onNewLink(link(first))
        release.countDown()
        pollUntil { session.state.value is SessionState.Active }
        model.reset(signedOut = false)
        pollUntil { model.state.value.invitation != null }
        assertEquals(
            first,
            model.state.value.invitation
                ?.token,
        )
        assertEquals(AuthStep.Invitation, model.state.value.step)
    }

    @Test
    fun linkDuringAFailedSignInOpensAfterTheFailure() {
        val model = model { if (route(it) == "POST /api/auth/sign-in") held(json(401, """{"code":"Auth.InvalidCredentials"}""")) else null }
        model.signInAsAsha()
        model.onNewLink(link(first))
        release.countDown()
        pollUntil { model.state.value.invitation != null }
        assertEquals(
            first,
            model.state.value.invitation
                ?.token,
        )
        assertEquals(
            InvitationStatus.Ready,
            model.state.value.invitation
                ?.status,
        )
    }

    @Test
    fun linksDuringAnAcceptanceAreHandledAfterItAndTheAcceptedOneNeverAgain() {
        val model =
            model { request ->
                if (route(request) == "POST /api/invitations/accept") held(json(200, sessionJson("a2", "r2", "s2"))) else null
            }
        runBlocking { session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), false) }
        model.onNewLink(link(first))
        model.accept(signedIn = true)
        model.onNewLink(link(second))
        model.onNewLink(link(first))
        release.countDown()
        pollUntil {
            model.state.value.invitation
                ?.token == second
        }
        assertEquals(1, routes.count("POST /api/invitations/accept"))
        model.onNewLink(link(first))
        assertEquals(
            second,
            model.state.value.invitation
                ?.token,
        )
    }

    @Test
    fun signOutDropsALinkThatArrivedDuringSignIn() {
        val model = model { if (route(it) == "POST /api/auth/sign-in") held(json(401, """{"code":"Auth.InvalidCredentials"}""")) else null }
        model.signInAsAsha()
        model.onNewLink(link(first))
        model.reset(signedOut = true)
        release.countDown()
        pollUntil { routes.count("POST /api/auth/sign-in") == 1 }
        Thread.sleep(SETTLE_MS)
        assertNull(model.state.value.invitation)
    }

    @Test
    fun linkWhileEditingAnIntakeLeavesTheIntakeTaskAndWorkspaceUntouched() {
        val model = model { null }
        runBlocking { session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), false) }
        var resets = 0
        val hooks =
            object : ShellHooks {
                override fun resetWorkspace(signedOut: Boolean) {
                    resets++
                }

                override fun openJob(jobId: String) = Unit
            }
        val shell =
            GarageModel(
                session,
                object : AppearancePort {
                    override suspend fun load() = Appearance()

                    override suspend fun save(appearance: Appearance) = Unit
                },
                hooks,
                startServices = {},
            )
        shell.start()
        shell.dispatch(ShellAction.NewJob)
        val before = resets
        model.onNewLink(link(first))
        assertEquals(
            first,
            model.state.value.invitation
                ?.token,
        )
        model.dismissInvitation()
        assertTrue(shell.state.value.intake)
        assertEquals(before, resets)
    }

    private companion object {
        const val SETTLE_MS = 200L
    }
}

package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.auth.AuthRepository
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.auth.AuthAction
import com.sankrav.garage.features.auth.AuthModel
import com.sankrav.garage.features.auth.AuthStep
import com.sankrav.garage.features.auth.InvitationLinks
import com.sankrav.garage.features.auth.InvitationStatus
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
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
import java.time.Instant

@OptIn(ExperimentalCoroutinesApi::class)
internal class AuthModelTest {
    private val token = "Invite_" + "t".repeat(79)
    private val link = "https://garage.example.in/accept-invitation?token=$token"
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private lateinit var routes: PathRoutes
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

    private fun model(
        saved: SavedStateHandle = SavedStateHandle(),
        handler: (RecordedRequest) -> MockResponse?,
    ): AuthModel {
        routes = PathRoutes(handler)
        server.dispatcher = routes
        server.start()
        val api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, FakeSecretStore(), scope)
        return AuthModel(AuthRepository(api, session), InvitationLinks("garage.example.in", ""), saved)
    }

    private fun AuthModel.signInAs(password: String) {
        form.email = "asha@example.test"
        form.password = password
        signIn()
    }

    @Test
    fun unverifiedSignInCarriesTheAttemptEmailIntoVerification() {
        val model = model { if (route(it) == "POST /api/auth/sign-in") json(403, """{"code":"Auth.EmailNotVerified"}""") else null }
        model.signInAs("long-enough")
        pollUntil { model.state.value.unverified }
        assertEquals("", model.form.password)
        model.verifyUnverified()
        assertEquals(AuthStep.Verify, model.state.value.step)
        assertEquals("asha@example.test", model.state.value.targetEmail)
    }

    @Test
    fun rateLimitedSignInWaitsForRetryAfterWithoutCallingAgain() {
        val model =
            model {
                if (route(it) == "POST /api/auth/sign-in") {
                    MockResponse
                        .Builder()
                        .code(429)
                        .addHeader("Retry-After", "30")
                        .addHeader("Content-Type", "application/json")
                        .body("""{"code":"RateLimit.Exceeded"}""")
                        .build()
                } else {
                    null
                }
            }
        model.signInAs("long-enough")
        pollUntil { model.state.value.error != null }
        val until =
            model.state.value.cooldowns
                .getValue(AuthAction.SignIn)
        assertTrue(until.isAfter(Instant.now().plusSeconds(20)))
        model.signInAs("long-enough")
        assertEquals(1, routes.count("POST /api/auth/sign-in"))
    }

    @Test
    fun registrationStartsTheResendCooldown() {
        val model = model { if (route(it) == "POST /api/auth/register") json(200, """{"message":"sent"}""") else null }
        model.form.displayName = "Asha"
        model.form.email = "asha@example.test"
        model.register()
        pollUntil { model.state.value.step == AuthStep.Verify }
        model.resendVerification()
        assertEquals(0, routes.count("POST /api/auth/resend-verification"))
        assertTrue(
            model.state.value.cooldowns
                .getValue(AuthAction.Resend)
                .isAfter(Instant.now()),
        )
    }

    @Test
    fun pendingInvitationSurvivesSignInAndJoinsOnce() {
        val model =
            model { request ->
                when (route(request)) {
                    "POST /api/auth/sign-in" -> {
                        json(200, sessionJson("a1", "r1", "s1"))
                    }

                    "POST /api/invitations/accept" -> {
                        if (request.headers["Authorization"] == null) {
                            json(401, """{"code":"Invitation.SignInRequired"}""")
                        } else {
                            json(200, sessionJson("a2", "r2", "s2"))
                        }
                    }

                    else -> {
                        null
                    }
                }
            }
        model.onLaunch(link, recreated = false)
        model.accept(signedIn = false)
        pollUntil {
            model.state.value.invitation
                ?.status == InvitationStatus.SignInRequired
        }
        model.signInForInvitation()
        model.signInAs("long-enough")
        pollUntil { session.state.value is SessionState.Active }
        model.reset()
        assertEquals(
            InvitationStatus.Ready,
            model.state.value.invitation
                ?.status,
        )
        assertEquals("", model.form.password)
        model.accept(signedIn = true)
        pollUntil { model.state.value.invitation == null }
        assertEquals(2, routes.count("POST /api/invitations/accept"))
        assertEquals("Bearer a1", routes.requests.last { route(it) == "POST /api/invitations/accept" }.headers["Authorization"])
    }

    @Test
    fun signOutDropsThePendingInvitationAndItsReopenMarker() {
        val saved = SavedStateHandle()
        val model = model(saved) { null }
        model.onLaunch(link, recreated = false)
        assertEquals(AuthStep.Invitation, model.state.value.step)
        model.reset(signedOut = false)
        assertEquals(
            InvitationStatus.Ready,
            model.state.value.invitation
                ?.status,
        )
        model.reset(signedOut = true)
        assertNull(model.state.value.invitation)
        assertEquals(AuthStep.SignIn, model.state.value.step)
        // After process death the next person's launch must not reopen the previous person's invitation.
        val api = GarageApi(server.url("/api/").toString(), "test")
        val recreated = AuthModel(AuthRepository(api, session), InvitationLinks("garage.example.in", ""), saved)
        recreated.onLaunch(link, recreated = true)
        assertNull(recreated.state.value.invitation)
        assertEquals(AuthStep.SignIn, recreated.state.value.step)
    }

    @Test
    fun repeatedAndSettledLinksNeverReopenTheInvitation() {
        val model = model { null }
        model.onLaunch(link, recreated = false)
        model.onLaunch(link, recreated = false)
        model.onNewLink(link)
        assertEquals(AuthStep.Invitation, model.state.value.step)
        model.dismissInvitation()
        model.onNewLink(link)
        assertNull(model.state.value.invitation)
    }

    @Test
    fun processDeathReopensOnlyAnUnsettledLaunchInvitation() {
        val settled = model(SavedStateHandle(mapOf("invitation.settled" to true))) { null }
        settled.onLaunch(link, recreated = true)
        assertNull(settled.state.value.invitation)
        val api = GarageApi(server.url("/api/").toString(), "test")
        val reopened = AuthModel(AuthRepository(api, session), InvitationLinks("garage.example.in", ""), SavedStateHandle())
        reopened.onLaunch(link, recreated = true)
        assertEquals(
            InvitationStatus.Ready,
            reopened.state.value.invitation
                ?.status,
        )
    }

    @Test
    fun malformedLinkOpensTheInvitationStepWithAnError() {
        val model = model { null }
        model.onLaunch("https://garage.example.in/accept-invitation?token=a&token=b", recreated = false)
        assertEquals(AuthStep.Invitation, model.state.value.step)
        assertNull(model.state.value.invitation)
        assertTrue(model.state.value.error != null)
    }
}

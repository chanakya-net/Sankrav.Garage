package com.sankrav.garage

import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_UNAUTHORIZED
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionParticipant
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.intake.IntakeFinished
import com.sankrav.garage.theme.Appearance
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.setMain
import mockwebserver3.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
internal class GarageModelTest {
    private class Hooks : ShellHooks {
        var beforeReset: () -> Unit = {}
        var resets = 0
        val signedOut = mutableListOf<Boolean>()
        val opened = mutableListOf<String>()

        override fun resetWorkspace(signedOut: Boolean) {
            beforeReset()
            resets++
            this.signedOut += signedOut
        }

        override fun openJob(jobId: String) {
            opened += jobId
        }
    }

    private class Settings : AppearancePort {
        override suspend fun load() = Appearance()

        override suspend fun save(appearance: Appearance) = Unit
    }

    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val routes =
        PathRoutes { request ->
            when (route(request)) {
                "POST /api/auth/refresh" -> json(200, sessionJson("a2", "r2", "s2", workshopJson(WORKSHOP_B, MEMBER_B)))
                else -> null
            }
        }
    private val hooks = Hooks()
    private lateinit var session: SessionCoordinator
    private lateinit var model: GarageModel

    @Before
    fun setUp() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
        server.dispatcher = routes
        server.start()
        session = SessionCoordinator(GarageApi(server.url("/api/").toString(), "test"), FakeSecretStore(), scope)
        session.register(
            object : SessionParticipant {
                override suspend fun pendingWork(userId: String) = PendingWork(drafts = 2)
            },
        )
        model = GarageModel(session, Settings(), hooks, startServices = { session.restore() })
        model.start()
    }

    @After
    fun tearDown() {
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    private fun signIn() =
        runBlocking {
            val response = garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1"))
            session.install(response, remember = false)
            pollUntil { model.state.value.workspace != null }
        }

    @Test
    fun workspaceChangeResetsFeaturesAndReturnsToTheJobBook() {
        signIn()
        val before = hooks.resets
        model.dispatch(ShellAction.Navigate(Destination.Settings))
        assertEquals(Destination.Settings, model.state.value.destination)
        runBlocking { session.selectWorkshop(WORKSHOP_B) }
        pollUntil {
            model.state.value.workspace
                ?.workshop
                ?.workshopId == WORKSHOP_B
        }
        assertTrue(hooks.resets >= before + 1)
        assertEquals(Destination.Jobs, model.state.value.destination)
    }

    @Test
    fun finishedIntakeOpensTheJobOnceAndRaisesGuidedCaptureOnce() {
        signIn()
        model.dispatch(ShellAction.NewJob)
        assertTrue(model.state.value.intake)
        val finished = IntakeFinished("job-1", guidedCapture = true)
        model.dispatch(ShellAction.IntakeDone(finished))
        model.dispatch(ShellAction.IntakeDone(finished))
        assertEquals(listOf("job-1"), hooks.opened)
        val state = model.state.value
        assertEquals("job-1", state.capture?.jobId)
        assertEquals(state.workspace?.epoch, state.capture?.epoch)
        assertTrue(!state.intake && state.notice != null)
        model.dispatch(ShellAction.CaptureHandled)
        assertNull(model.state.value.capture)
    }

    @Test
    fun signOutCountsDraftsThenClearsFeaturesBeforeTheNetwork() {
        signIn()
        model.dispatch(ShellAction.SignOut)
        pollUntil { model.state.value.signOut is SignOutPrompt.Ready }
        assertEquals(2, (model.state.value.signOut as SignOutPrompt.Ready).work?.drafts)
        val before = hooks.resets
        assertTrue("signing in keeps per-person state such as an invitation", hooks.signedOut.none { it })
        hooks.beforeReset = { assertTrue(session.state.value is SessionState.Locked) }
        model.dispatch(ShellAction.ConfirmSignOut)
        assertTrue(hooks.resets > before)
        assertTrue("an explicit sign-out drops per-person state", hooks.signedOut.last())
        pollUntil { model.state.value.session is SessionState.SignedOut }
        assertNull(model.state.value.workspace)
    }

    @Test
    fun sessionSignOutResetsAsSignedOut() {
        signIn()
        hooks.signedOut.clear()
        runBlocking { session.signOut() }
        pollUntil { model.state.value.session is SessionState.SignedOut }
        assertEquals(listOf(true), hooks.signedOut.distinct())
    }

    @Test
    fun expiredSessionResetsAsSignedOut() {
        signIn()
        hooks.signedOut.clear()
        val epoch = checkNotNull(model.state.value.workspace).epoch
        // A 401 whose refresh comes back for another workshop cannot be trusted: the session ends without sign-out.
        val failure = runCatching { runBlocking { session.read(epoch) { throw ApiFailure(HTTP_UNAUTHORIZED) } } }.exceptionOrNull()
        assertTrue(failure != null)
        pollUntil { model.state.value.session is SessionState.SignedOut }
        assertEquals(listOf(true), hooks.signedOut.distinct())
    }

    @Test
    fun lostNetworkIsShownUntilItReturns() {
        val network = MutableStateFlow(false)
        val shell = GarageModel(session, Settings(), hooks, startServices = {}, network = network)
        shell.start()
        assertTrue(shell.state.value.offline)
        network.value = true
        assertTrue(!shell.state.value.offline)
    }

    @Test
    fun backClosesTheTopmostLayerFirst() {
        signIn()
        model.dispatch(ShellAction.Navigate(Destination.Settings))
        model.dispatch(ShellAction.OpenSwitcher)
        model.dispatch(ShellAction.Back)
        assertTrue(!model.state.value.switcher)
        assertEquals(Destination.Settings, model.state.value.destination)
        model.dispatch(ShellAction.Back)
        assertEquals(Destination.Jobs, model.state.value.destination)
        assertTrue(!model.state.value.canGoBack)
    }
}

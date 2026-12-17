package com.sankrav.garage

import androidx.lifecycle.SavedStateHandle
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.WorkshopRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.features.workshop.SetupField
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
import mockwebserver3.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

@OptIn(ExperimentalCoroutinesApi::class)
internal class WorkshopModelTest {
    private val server = MockWebServer()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val release = CountDownLatch(1)
    private val routes =
        PathRoutes { request ->
            when (route(request)) {
                "POST /api/auth/refresh" -> {
                    release.await(5, TimeUnit.SECONDS)
                    json(200, sessionJson("a2", "r2", "s2", workshopJson(WORKSHOP_B, MEMBER_B)))
                }

                else -> {
                    null
                }
            }
        }
    private lateinit var session: SessionCoordinator
    private lateinit var model: WorkshopModel

    @Before
    fun setUp() {
        Dispatchers.setMain(UnconfinedTestDispatcher())
        server.dispatcher = routes
        server.start()
        val api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, FakeSecretStore(), scope)
        model = WorkshopModel(WorkshopRepository(api, session, FakeSecretStore()), session, SavedStateHandle())
        runBlocking {
            session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), remember = false)
        }
    }

    @After
    fun tearDown() {
        release.countDown()
        scope.cancel()
        server.close()
        Dispatchers.resetMain()
    }

    @Test
    fun blankSetupNeverReachesTheServer() {
        model.create(epoch = 1)
        assertEquals(setOf(SetupField.Name, SetupField.Phone, SetupField.Address), model.state.value.fieldErrors.keys)
        assertEquals(0, routes.count("POST /api/workshops"))
    }

    @Test
    fun switchingIgnoresTheActiveWorkshopAndDuplicateTaps() {
        model.select(WORKSHOP_A, activeId = WORKSHOP_A)
        assertEquals(0, routes.count("POST /api/auth/refresh"))
        model.select(WORKSHOP_B, activeId = WORKSHOP_A)
        model.select(WORKSHOP_B, activeId = WORKSHOP_A)
        assertEquals(WORKSHOP_B, model.state.value.selecting)
        release.countDown()
        pollUntil { (session.state.value as? SessionState.Active)?.workspace?.workshop?.workshopId == WORKSHOP_B }
        pollUntil { model.state.value.selecting == null }
        assertEquals(1, routes.count("POST /api/auth/refresh"))
    }
}

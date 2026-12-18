package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.IntakeSubmitter
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeState
import com.sankrav.garage.features.intake.IntakeStep
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import mockwebserver3.SocketEffect
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * A Garage stand-in for intake and customer tests: one adviser session, two customers who share a phone, and a job
 * endpoint that commits each request key once and replays it afterwards. Models run on a single "main" thread.
 */
@OptIn(ExperimentalCoroutinesApi::class)
internal class IntakeFixture : AutoCloseable {
    val main = Executors.newSingleThreadExecutor().asCoroutineDispatcher()
    val committed = ConcurrentHashMap<String, String>()
    val dropNextJobReply = AtomicBoolean()

    @Volatile
    var customersBody = "[$RAVI,$MEENA]"

    /** Overrides a route, such as "POST /api/customers", with a fixed response. */
    val overrides = ConcurrentHashMap<String, () -> MockResponse>()
    val routes = PathRoutes(::respond)
    val server = MockWebServer()
    private val io = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    val operations = FakeOperationDao()
    val drafts = FakeDraftDao()
    val workspace: Workspace
    val customers: CustomerRepository
    private val jobs: JobRepository

    init {
        Dispatchers.setMain(main)
        server.dispatcher = routes
        server.start()
        val api = GarageApi(server.url("/api/").toString(), "test")
        val session = SessionCoordinator(api, FakeSecretStore(), io)
        runBlocking {
            session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")), remember = false)
        }
        workspace = (session.state.value as SessionState.Active).workspace
        customers = CustomerRepository(api, session)
        jobs = JobRepository(api, session)
    }

    fun journal() = OperationJournal(operations, drafts, XorCipher(), FakeTransactor())

    fun store() = IntakeDraftStore(drafts, operations)

    fun submitter() = IntakeSubmitter(jobs, journal())

    private val models = CopyOnWriteArrayList<IntakeModel>()

    /** A model over the same database, as after recreation or a restarted process. */
    fun model() = IntakeModel(customers, store(), IntakeSubmitter(jobs, journal())).also { models += it }

    fun <T> onMain(block: () -> T): T = runBlocking { withContext(main) { block() } }

    fun count(route: String) = routes.count(route)

    fun bodies(route: String) = routes.requests.filter { route(it) == route }.map { it.body!!.utf8() }

    private fun respond(request: RecordedRequest): MockResponse? {
        val key = route(request)
        overrides[key]?.let { return it() }
        return when (key) {
            "GET /api/customers" -> json(200, customersBody)
            "POST /api/jobs" -> openJob(request)
            "POST /api/customers" -> json(201, KIRAN)
            "PATCH /api/customers/c1" -> json(200, RAVI)
            "POST /api/vehicles" -> json(201, """{"id":"v9","customerId":"c2","registrationNumber":"KA05EF9999"}""")
            "PATCH /api/vehicles/v1" -> json(200, """{"id":"v1","customerId":"c2","registrationNumber":"KA01AB1234"}""")
            else -> null
        }
    }

    private fun openJob(request: RecordedRequest): MockResponse {
        val body = request.body!!.utf8()
        val requestKey =
            garageJson
                .parseToJsonElement(body)
                .jsonObject
                .getValue("requestKey")
                .jsonPrimitive.content
        val previous = committed.putIfAbsent(requestKey, body)
        return when {
            previous != null && previous != body -> json(409, """{"status":409,"code":"Job.RequestKeyReused"}""")
            dropNextJobReply.getAndSet(false) -> dropped()
            else -> json(if (previous == null) 201 else 200, GarageApiTest.JOB)
        }
    }

    override fun close() {
        // Stop every model before the main dispatcher goes, so nothing resumes on a missing one.
        onMain { models.forEach { it.viewModelScope.cancel() } }
        // A cancelled call still resumes on Main when its I/O returns; wait for that while Main still exists.
        runBlocking {
            withTimeout(AWAIT_MS) { models.forEach { it.viewModelScope.coroutineContext[Job]?.join() } }
        }
        Dispatchers.resetMain()
        io.cancel()
        server.close()
        main.close()
    }

    companion object {
        const val RAVI =
            """{"id":"c1","name":"Ravi","phone":"+91 98450 00000","email":"ravi@example.test","createdAt":"2026-12-01T10:00:00+00:00",
            "vehicles":[{"id":"v1","customerId":"c1","registrationNumber":"KA01AB1234","makeModel":"Swift","lastOdometerKm":42000}]}"""
        const val MEENA =
            """{"id":"c2","name":"Meena","phone":"9845000000","createdAt":"2026-12-02T10:00:00+00:00",
            "vehicles":[{"id":"v2","customerId":"c2","registrationNumber":"KA02CD5678"}]}"""
        const val KIRAN = """{"id":"c3","name":"Kiran","phone":"9845000000","createdAt":"2026-12-17T10:00:00+00:00","vehicles":[]}"""

        fun customer(body: String): CustomerDto = garageJson.decodeFromString(body)

        /** The server commits the request, then the connection drops before the reply arrives. */
        fun dropped(): MockResponse = MockResponse.Builder().onResponseStart(SocketEffect.ShutdownConnection).build()
    }
}

internal fun IntakeModel.enterEstimate() {
    next()
    next()
    setEstimate("1250.50")
}

/** Searches by the shared phone and picks Ravi's car from the settled results, as a person would. */
internal fun IntakeFixture.pickRavi(model: IntakeModel): CustomerDto {
    onMain { model.search("98450") }
    val ravi =
        model
            .await { it.search.searched }
            .search.results
            .first { it.id == "c1" }
    onMain { model.pick(ravi, ravi.vehicles.single()) }
    model.await { it.step == IntakeStep.Details && it.selected }
    return ravi
}

/** Waits up to ten seconds for a state the predicate accepts. */
internal fun <T> Flow<T>.await(predicate: (T) -> Boolean): T = runBlocking { withTimeout(AWAIT_MS) { first(predicate) } }

internal fun IntakeModel.await(predicate: (IntakeState) -> Boolean): IntakeState = state.await(predicate)

/** Polls a condition set by another thread, for up to ten seconds. */
internal fun awaitTrue(condition: () -> Boolean) {
    val deadline = System.currentTimeMillis() + AWAIT_MS
    while (!condition()) {
        check(System.currentTimeMillis() < deadline) { "Condition not met" }
        Thread.sleep(POLL_MS)
    }
}

private const val AWAIT_MS = 10_000L
private const val POLL_MS = 20L

package com.sankrav.garage

import androidx.lifecycle.viewModelScope
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.features.jobs.JobsModel
import com.sankrav.garage.features.jobs.JobsState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExecutorCoroutineDispatcher
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

internal const val JOB_ID = "c0000000-0000-0000-0000-00000000000c"
internal const val OTHER_JOB = "d0000000-0000-0000-0000-00000000000d"
private const val CUSTOMER = "f0000000-0000-0000-0000-00000000000f"
private const val VEHICLE = "f1000000-0000-0000-0000-00000000000f"
private const val TIMEOUT_MS = 5_000L

/**
 * A real JobRepository against MockWebServer with a signed-in session, and a JobsModel whose main dispatcher is one
 * real thread, so the 300 ms search debounce and overlapping replies behave as on a phone.
 */
@OptIn(ExperimentalCoroutinesApi::class)
internal class JobsHarness(
    role: String = "Adviser",
    handler: (RecordedRequest) -> MockResponse?,
) : AutoCloseable {
    val server = MockWebServer()
    val routes =
        PathRoutes { request ->
            if (request.url.encodedPath == "/api/auth/sign-out") empty(HTTP_NO_CONTENT) else handler(request)
        }
    private val background = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    val session: SessionCoordinator
    val model: JobsModel

    init {
        server.dispatcher = routes
        server.start()
        val api = GarageApi(server.url("/api/").toString(), "test")
        session = SessionCoordinator(api, FakeSecretStore(), background)
        Dispatchers.setMain(main)
        install("a1", "r1", "s1", role)
        model = JobsModel(JobRepository(api, session), CustomerRepository(api, session))
    }

    val workspace: Workspace
        get() = (session.state.value as SessionState.Active).workspace

    /** Signs a new session in, which publishes a new workspace epoch. */
    fun install(
        access: String,
        refresh: String,
        sessionId: String,
        role: String = "Adviser",
    ) = runBlocking {
        val body = sessionJson(access, refresh, sessionId, active = workshopJson(WORKSHOP_A, MEMBER_A, role), role = role)
        session.install(garageJson.decodeFromString<AuthSessionResponse>(body), remember = false)
    }

    /** Runs model calls on the main thread, as the UI does. */
    fun act(block: JobsModel.() -> Unit) = runBlocking(main) { model.block() }

    fun bind() = act { bind(workspace) }

    fun await(predicate: (JobsState) -> Boolean): JobsState =
        runBlocking { withContext(Dispatchers.Default) { withTimeout(TIMEOUT_MS) { model.state.first(predicate) } } }

    fun requests(path: String) = routes.requests.filter { it.url.encodedPath == path }

    /** Waits for something outside the model's state, such as a request reaching the server. */
    fun waitFor(condition: () -> Boolean) {
        val deadline = System.nanoTime() + TimeUnit.MILLISECONDS.toNanos(TIMEOUT_MS)
        while (!condition()) {
            check(System.nanoTime() < deadline) { "Condition not met in time" }
            Thread.sleep(POLL_MS)
        }
    }

    override fun close() {
        act {
            reset()
            viewModelScope.cancel()
        }
        background.cancel()
        server.close()
    }

    private companion object {
        const val HTTP_NO_CONTENT = 204
        const val POLL_MS = 10L

        /** One main thread for every harness, never reset, so a late continuation always has somewhere to land. */
        val main: ExecutorCoroutineDispatcher by lazy {
            Executors
                .newSingleThreadExecutor { runnable -> Thread(runnable, "jobs-main").apply { isDaemon = true } }
                .asCoroutineDispatcher()
        }
    }
}

internal fun summaryJson(
    id: String,
    plate: String = "MH12AB1234",
    status: String = "Open",
    isAgeing: Boolean = false,
    daysOpen: Int = 2,
): String {
    val number = "J-" + id.take(4)
    return """
        {"id":"$id","jobNumber":"$number","workStatus":"$status","delayReason":"None","revision":1,
        "customerName":"Ravi Kumar","customerPhone":"9876543210","registrationNumber":"$plate","makeModel":"Maruti Swift",
        "openedAt":"2026-12-10T04:30:00Z","expectedHandover":"2026-12-20","isAgeing":$isAgeing,"daysOpen":$daysOpen}
        """.trimIndent()
}

internal fun bookJson(jobs: List<String>): String {
    val rows = jobs.joinToString(",")
    return """{"timeZone":"Asia/Kolkata","ageingAfterDays":7,"jobs":[$rows]}"""
}

/** A JobDetailDto body. Unspecified intake fields are absent, as the server omits nulls. */
internal fun detailJson(
    revision: Int,
    complaint: String = "Brakes squeak",
    handover: String = "2026-12-20",
    delay: String = "None",
    status: String = "Open",
    allowed: List<String> = listOf("InProgress", "Cancelled"),
): String {
    val statuses = allowed.joinToString(",") { "\"" + it + "\"" }
    return """
        {"id":"$JOB_ID","jobNumber":"J-0042","workStatus":"$status","delayReason":"$delay","revision":$revision,
        "customerId":"$CUSTOMER","vehicleId":"$VEHICLE","customerName":"Ravi Kumar","customerPhone":"9876543210",
        "registrationNumber":"MH12AB1234","makeModel":"Maruti Swift","openedAt":"2026-12-10T04:30:00Z",
        "updatedAt":"2026-12-16T04:30:00Z","expectedHandover":"$handover","timeZone":"Asia/Kolkata",
        "intake":{"odometerKm":42000,"fuelLevel":4,"complaint":"$complaint"},"previousOdometerKm":41000,
        "notes":[],"allowedStatuses":[$statuses]}
        """.trimIndent()
}

internal fun historyJson(): String =
    """
    [{"id":"h1","kind":"Opened","changes":[],"memberName":"Asha","at":"2026-12-10T04:30:00Z"},
    {"id":"h2","kind":"IntakeChanged","changes":[{"field":"expectedHandover","from":"2026-12-19","to":"2026-12-20"}],
    "memberName":"Asha","at":"2026-12-11T04:30:00Z"}]
    """.trimIndent()

internal fun conflictJson(current: String?): String =
    if (current == null) """{"code":"Job.RevisionConflict"}""" else """{"code":"Job.RevisionConflict","current":$current}"""

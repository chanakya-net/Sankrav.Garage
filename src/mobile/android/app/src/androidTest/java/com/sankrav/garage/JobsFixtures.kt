package com.sankrav.garage

import androidx.core.net.toUri
import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.features.jobs.JobsModel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.concurrent.thread

internal const val SHOWN_JOB = "c0000000-0000-0000-0000-00000000000c"

/** A loopback Garage API for UI tests: canned JSON by "METHOD /path", every request recorded. */
internal class FakeGarage(
    private val route: (method: String, path: String) -> Pair<Int, String>?,
) : AutoCloseable {
    @Volatile
    var limitJobs = false
    var includeQuery = false
    private val socket = ServerSocket(0, BACKLOG, InetAddress.getByName(LOOPBACK))
    val requests = CopyOnWriteArrayList<String>()
    val baseUrl: String = "http://" + LOOPBACK + ":" + socket.localPort + "/api/"

    init {
        thread(isDaemon = true, name = "fake-garage") {
            while (!socket.isClosed) {
                val client =
                    try {
                        socket.accept()
                    } catch (_: SocketException) {
                        break
                    }
                thread(isDaemon = true) { serve(client) }
            }
        }
    }

    private fun routeTarget(target: String) = if (includeQuery) target else target.substringBefore('?')

    private fun reply(
        method: String,
        target: String,
    ): Pair<Int, String> =
        if (limitJobs && target.substringBefore('?') == "/api/jobs") {
            TOO_MANY to """{"code":"RateLimit.Exceeded"}"""
        } else {
            route(method, routeTarget(target)) ?: (NOT_FOUND to UNROUTED)
        }

    private fun serve(client: Socket): Unit =
        client.use {
            val input = it.getInputStream().bufferedReader()
            val request = input.readLine() ?: return
            val (method, target) = request.split(" ").let { parts -> parts[0] to parts[1] }
            var length = 0
            while (true) {
                val header = input.readLine() ?: break
                if (header.isEmpty()) break
                if (header.startsWith("content-length:", ignoreCase = true)) length = header.substringAfter(':').trim().toInt()
            }
            if (length > 0) input.read(CharArray(length))
            requests += "$method $target"
            val (status, json) = reply(method, target)
            val retry = if (status == TOO_MANY) "Retry-After: 120\r\n" else ""
            val bytes = json.toByteArray()
            val head =
                "HTTP/1.1 $status X\r\nContent-Type: application/json\r\n${retry}Content-Length: " + bytes.size +
                    "\r\nConnection: close\r\n\r\n"
            try {
                it.getOutputStream().apply {
                    write(head.toByteArray())
                    write(bytes)
                    flush()
                }
            } catch (_: SocketException) {
                // Folding can cancel the request and close the client before the response is written.
                return
            }
        }

    override fun close() = socket.close()

    private companion object {
        const val BACKLOG = 50
        const val LOOPBACK = "127.0.0.1"
        const val TOO_MANY = 429
        const val NOT_FOUND = 404
        const val UNROUTED = """{"code":"Test.Unrouted"}"""
    }
}

private class MemorySecretStore : SecretStore {
    private val values = ConcurrentHashMap<String, String>()

    override suspend fun read(name: String): String? = values[name]

    override suspend fun write(
        name: String,
        value: String,
    ) {
        if (value.isEmpty()) values.remove(name) else values[name] = value
    }
}

/** A signed-in JobsModel against [server], for the given workshop role. */
internal class JobsFixture(
    val server: FakeGarage,
    role: String,
) : AutoCloseable {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val api = GarageApi(server.baseUrl, "test")
    val session = SessionCoordinator(api, MemorySecretStore(), scope)
    val model: JobsModel
    val workspace: Workspace

    init {
        val response = garageJson.decodeFromString<AuthSessionResponse>(signedIn(role))
        runBlocking { session.install(response) }
        workspace = (session.state.value as SessionState.Active).workspace
        model = JobsModel(JobRepository(api, session), CustomerRepository(api, session))
    }

    override fun close() {
        scope.cancel()
        server.close()
    }

    private fun signedIn(role: String): String {
        val now = Instant.now()
        val workshop =
            """{"workshopId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","name":"Sharma Motors","role":"$role","memberId":"$MEMBER"}"""
        return """
            {"accessToken":"a1","refreshToken":"r1","expiresAt":"${now.plusSeconds(900)}",
            "refreshTokenExpiresAt":"${now.plusSeconds(86400)}","sessionId":"s1",
            "user":{"id":"11111111-1111-1111-1111-111111111111","displayName":"Asha","emailVerified":true},
            "activeWorkshop":$workshop,"workshops":[$workshop]}
            """.trimIndent()
    }

    private companion object {
        const val MEMBER = "a0000000-0000-0000-0000-00000000000a"
    }
}

/** One Job Book row. */
internal fun summary(
    id: String,
    plate: String,
    customer: String,
    vehicle: String,
    status: String = "Open",
    extra: String = "",
): String {
    val number = if (id == SHOWN_JOB) SHOWN_NUMBER else (NUMBER_BASE + id.take(8).toInt()).toString()
    return """
        {"id":"$id","jobNumber":"$number","workStatus":"$status","revision":3,"customerName":"$customer",
        "customerPhone":"9876543210","registrationNumber":"$plate","makeModel":"$vehicle",
        "openedAt":"2026-12-14T04:30:00Z","expectedHandover":"2027-01-08"$extra}
        """.trimIndent()
}

/** A realistic book: delayed, overdue, ageing, unassigned and finished work side by side. */
internal fun sampleBook(): List<String> =
    listOf(
        summary(
            SHOWN_JOB,
            "MH12AB1234",
            "Ravi Kumar",
            "Maruti Swift",
            "InProgress",
            ""","delayReason":"WaitingForParts","expectedHandover":"2026-12-12",""" + assigned("Suresh").drop(1),
        ),
        summary(id(2), "KA01MJ4521", "Priya Nair", "Hyundai Creta"),
        summary(id(3), "22BH1234AA", "Arjun Mehta", "Tata Nexon EV", "WorkComplete", assigned()),
        summary(
            id(4),
            "DL3CAB1234",
            "Fatima Sheikh",
            "Honda City",
            extra = ""","delayReason":"WaitingForApproval","isAgeing":true,"daysOpen":12""",
        ),
        summary(id(5), "TN09BX7781", "Karthik R", "Toyota Innova Crysta", "InProgress", assigned()),
        summary(id(6), "GJ05KL0098", "Meena Patel", "Mahindra XUV700"),
    )

internal fun bookOf(rows: List<String>): String =
    """{"timeZone":"Asia/Kolkata","ageingAfterDays":7,"jobs":[""" + rows.joinToString(",") + "]}"

internal fun id(index: Int): String = "%08d-0000-0000-0000-000000000000".format(index)

private fun assigned(name: String = "Imran") = ""","assignee":{"memberId":"$MECHANIC","displayName":"$name","role":"Mechanic"}"""

internal fun shownDetail(
    status: String = "InProgress",
    allowed: String = """"WorkComplete","Cancelled"""",
): String =
    """
    {"id":"$SHOWN_JOB","jobNumber":"$SHOWN_NUMBER","workStatus":"$status","delayReason":"WaitingForParts","revision":7,
    "customerId":"f0000000-0000-0000-0000-00000000000f","vehicleId":"f1000000-0000-0000-0000-00000000000f",
    "customerName":"Ravi Kumar","customerPhone":"9876543210","registrationNumber":"MH12AB1234","makeModel":"Maruti Swift",
    "openedAt":"2026-12-14T04:30:00Z","updatedAt":"2026-12-16T09:10:00Z","expectedHandover":"2026-12-12",
    "timeZone":"Asia/Kolkata","intake":{"odometerKm":48210,"fuelLevel":3,"complaint":"Brakes squeak when cold",
    "requestedWork":"Service and brake check"},"assignee":{"memberId":"$MECHANIC","displayName":"Suresh","role":"Mechanic"},
    "previousOdometerKm":41000,"notes":[],"allowedStatuses":[$allowed]}
    """.trimIndent()

internal fun shownHistory(): String =
    """
    [{"id":"h1","kind":"Opened","changes":[],"memberName":"Asha","at":"2026-12-14T04:30:00Z"},
    {"id":"h2","kind":"AssignmentChanged","changes":[{"field":"assignee","from":null,"to":"Suresh"}],
    "memberName":"Asha","at":"2026-12-14T05:00:00Z"},
    {"id":"h3","kind":"StatusChanged","changes":[{"field":"workStatus","from":"Open","to":"InProgress"}],
    "memberName":"Suresh","at":"2026-12-15T03:45:00Z"},
    {"id":"h4","kind":"DelayReasonChanged","changes":[{"field":"delayReason","from":"None","to":"WaitingForParts"}],
    "memberName":"Suresh","at":"2026-12-16T09:10:00Z"},
    {"id":"h5","kind":"IntakeChanged","changes":[{"field":"complaint","from":"Noise","to":"Brake squeak"},
    {"field":"requestedWork","from":null,"to":"Inspect brakes"}],"memberName":"Asha","at":"2026-12-16T09:10:00Z"}]
    """.trimIndent()

internal fun assigneesJson(): String =
    """[{"memberId":"$MECHANIC","displayName":"Suresh","role":"Mechanic"},{"memberId":"${id(
        9,
    )}","displayName":"Imran","role":"Mechanic"}]"""

private const val MECHANIC = "e0000000-0000-0000-0000-00000000000e"
internal const val SHOWN_NUMBER = "1042"
private const val NUMBER_BASE = 1042

internal fun dashboardServer(
    rows: List<String>,
    detailJson: String,
): FakeGarage {
    val job = "/api/jobs/" + SHOWN_JOB
    val id = "f0000000-0000-0000-0000-00000000000f"
    val contact =
        """
        {"id":"$id","name":"Current contact","phone":"9123456789","createdAt":"2026-12-01T00:00:00Z","vehicles":[]}
        """.trimIndent()
    val server =
        FakeGarage { method, target ->
            val path = target.substringBefore('?')
            when ("$method $path") {
                "GET /api/jobs" -> {
                    val statuses = target.toUri().getQueryParameter("status")?.split(",")
                    200 to
                        bookOf(rows.filter { row -> statuses == null || org.json.JSONObject(row).getString("workStatus") in statuses })
                }

                "GET /api/jobs/assignees" -> {
                    200 to assigneesJson()
                }

                "GET $job" -> {
                    200 to detailJson
                }

                "GET /api/customers/$id" -> {
                    200 to contact
                }

                "PATCH /api/customers/$id" -> {
                    200 to contact.replace("}", ""","email":"owner@example.test"}""")
                }

                "GET $job/history" -> {
                    200 to shownHistory()
                }

                else -> {
                    null
                }
            }
        }
    server.includeQuery = true
    return server
}

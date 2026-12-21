package com.sankrav.garage

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.ApiFailure
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobEventDto
import com.sankrav.garage.core.api.JobEventKind
import com.sankrav.garage.core.api.JobFilter
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.JsonBody
import com.sankrav.garage.core.api.NetworkFailure
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.JsonObject
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.SocketEffect
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.time.Clock
import java.time.Instant
import java.time.ZoneOffset

internal class GarageApiTest {
    private val now = Instant.parse("2026-12-17T10:00:00Z")
    private val clock = Clock.fixed(now, ZoneOffset.UTC)

    private suspend fun withServer(block: suspend (MockWebServer, GarageApi) -> Unit) {
        val server = MockWebServer()
        server.start()
        try {
            block(server, GarageApi(server.url("/api/").toString(), "SankravGarageAndroid/0.1.0", clock))
        } finally {
            server.close()
        }
    }

    private suspend fun failureOf(action: suspend () -> Unit): Exception {
        try {
            action()
        } catch (failure: ApiFailure) {
            return failure
        } catch (failure: NetworkFailure) {
            return failure
        } catch (failure: ProtocolFailure) {
            return failure
        }
        fail("Expected a failure")
        throw AssertionError()
    }

    @Test
    fun sendsUserAgentAndMapsSafeProblemCode() =
        runTest {
            withServer { server, api ->
                server.enqueue(
                    json(429, """{"status":429,"code":"RateLimit.Exceeded","title":"Too many attempts","traceId":"t"}""")
                        .newBuilder()
                        .addHeader("Retry-After", "15")
                        .build(),
                )
                val failure = failureOf { api.exchange(ApiCall(Verb.Post, "identity/app/start", body = JsonBody("{}"))) } as ApiFailure
                assertEquals(429, failure.status)
                assertEquals("RateLimit.Exceeded", failure.code)
                assertEquals(now.plusSeconds(15), failure.retryAt)
                assertEquals("SankravGarageAndroid/0.1.0", server.takeRequest().headers["User-Agent"])
            }
        }

    @Test
    fun rejectsAbsoluteOrTraversalPaths() =
        runTest {
            val api = GarageApi("https://garage.invalid/api/", "SankravGarageAndroid/0.1.0")
            for (bad in listOf("https://other.invalid/x", "../secret", "/leading-slash", "jobs?raw=1", "api/jobs", "jobs/")) {
                try {
                    api.exchange(ApiCall(Verb.Get, bad))
                    fail("Expected rejection for $bad")
                } catch (_: IllegalArgumentException) {
                    // Expected path validation failure.
                }
            }
        }

    @Test
    fun relativeRequestHasExactlyOneApiPrefix() =
        runTest {
            withServer { server, api ->
                server.enqueue(json(200, """{"timeZone":"Asia/Kolkata","ageingAfterDays":7,"jobs":[]}"""))
                val filter = JobFilter(JobWorkStatus.ACTIVE, assignedToMe = true, search = "  KA01 & co  ")
                api.get<JsonObject>("jobs", "token-1", JobRepository.query(filter))
                val request = server.takeRequest()
                assertEquals("/api/jobs", request.url.encodedPath)
                assertEquals("Open,InProgress,WorkComplete", request.url.queryParameter("status"))
                assertNull(request.url.queryParameter("statuses"))
                assertEquals("me", request.url.queryParameter("assigned"))
                assertEquals("KA01 & co", request.url.queryParameter("search"))
                assertEquals("Bearer token-1", request.headers["Authorization"])
                assertEquals(emptyMap<String, String>(), JobRepository.query(JobFilter(statuses = null)))
            }
        }

    @Test
    fun noContentSucceedsWithoutDecoding() =
        runTest {
            withServer { server, api ->
                server.enqueue(empty(204))
                server.enqueue(empty(204))
                api.sendNoContent(Verb.Post, "auth/sign-out", null, JsonObject(emptyMap()))
                val decoded = failureOf { api.send<JsonObject>(Verb.Post, "auth/sign-out", null, JsonObject(emptyMap())) }
                assertTrue(decoded is ProtocolFailure)
            }
        }

    @Test
    fun conflictKeepsTypedCurrentRecordAndLineIds() =
        runTest {
            withServer { server, api ->
                val current = JOB.replace("\"revision\":8", "\"revision\":11")
                val line = "c0000000-0000-0000-0000-00000000000c"
                server.enqueue(
                    json(
                        409,
                        """{"status":409,"code":"Job.RevisionConflict","title":"x","traceId":"t","current":$current,""" +
                            """"lineIds":["$line","../bad"],"errors":[{"code":"Intake.OdometerKm","description":"d"}]}""",
                    ),
                )
                val failure = failureOf { api.send<JobDetailDto>(Verb.Patch, "jobs/j1/intake", "t", JsonObject(emptyMap())) }
                failure as ApiFailure
                assertEquals("Job.RevisionConflict", failure.code)
                assertEquals(11, failure.currentAs<JobDetailDto>()?.revision)
                assertEquals(listOf(line), failure.lineIds)
                assertEquals(listOf("Intake.OdometerKm"), failure.fieldCodes)
                assertEquals("PATCH", server.takeRequest().method)
            }
        }

    @Test
    fun retryAfterAcceptsSecondsAndHttpDate() =
        runTest {
            withServer { server, api ->
                val headers =
                    listOf(
                        "120",
                        "Thu, 17 Dec 2026 10:05:00 GMT",
                        "soon",
                        "-4",
                        "Thu, 17 Dec 2026 09:59:00 GMT",
                        "Fri, 18 Dec 2026 10:00:01 GMT",
                    )
                for (value in headers) {
                    server.enqueue(json(429, """{"code":"RateLimit.Exceeded"}""").newBuilder().addHeader("Retry-After", value).build())
                }
                val seen = headers.map { (failureOf { api.get<JsonObject>("jobs", "t") } as ApiFailure).retryAt }
                assertEquals(listOf(now.plusSeconds(120), Instant.parse("2026-12-17T10:05:00Z"), null, null, null, null), seen)
            }
        }

    @Test
    fun serviceUnavailableIsTypedAndRetryable() =
        runTest {
            withServer { server, api ->
                server.enqueue(
                    json(503, """{"status":503,"code":"RateLimit.Unavailable","title":"x","traceId":"t"}""")
                        .newBuilder()
                        .addHeader("Retry-After", "5")
                        .build(),
                )
                server.enqueue(json(500, "<html>stack trace</html>"))
                val unavailable = failureOf { api.get<JsonObject>("jobs", "t") } as ApiFailure
                assertEquals(503, unavailable.status)
                assertEquals("RateLimit.Unavailable", unavailable.code)
                assertEquals(now.plusSeconds(5), unavailable.retryAt)
                val unexpected = failureOf { api.get<JsonObject>("jobs", "t") } as ApiFailure
                assertEquals(500, unexpected.status)
                assertNull(unexpected.code)
            }
        }

    @Test
    fun deleteCarriesOptionalBodyAndPutIsDistinct() =
        runTest {
            withServer { server, api ->
                repeat(3) { server.enqueue(empty(204)) }
                api.sendNoContent(Verb.Delete, "jobs/j1/lines/l1", "t", garageJson.parseToJsonElement("""{"expectedRevision":3}"""))
                api.sendNoContent(Verb.Delete, "workshops/w1/members/m1", "t", null)
                api.sendNoContent(Verb.Put, "jobs/j1/assignment", "t", garageJson.parseToJsonElement("""{"memberId":null}"""))
                val withBody = server.takeRequest()
                assertEquals("DELETE", withBody.method)
                assertEquals("""{"expectedRevision":3}""", withBody.body?.utf8())
                val bare = server.takeRequest()
                assertEquals("DELETE", bare.method)
                assertEquals(0L, bare.bodySize)
                assertEquals("PUT", server.takeRequest().method)
            }
        }

    @Test
    fun lostReplyMayHaveReachedServerButRefusedConnectionDidNot() =
        runTest {
            withServer { server, api ->
                server.enqueue(MockResponse.Builder().onResponseStart(SocketEffect.ShutdownConnection).build())
                val lost = failureOf { api.exchange(ApiCall(Verb.Post, "jobs", "t", JsonBody("{}"))) } as NetworkFailure
                assertTrue(lost.mayHaveReachedServer)
            }
            val closed = MockWebServer()
            closed.start()
            val base = closed.url("/api/").toString()
            closed.close()
            val refused = failureOf { GarageApi(base, "agent").exchange(ApiCall(Verb.Post, "jobs", body = JsonBody("{}"))) }
            assertFalse((refused as NetworkFailure).mayHaveReachedServer)
        }

    @Test
    fun unknownEnumValuesDecodeToUnknown() {
        val event =
            garageJson.decodeFromString<JobEventDto>(
                """{"id":"e1","kind":"PaymentTaken","changes":[],"at":"2026-12-17T10:00:00.1234567+05:30","extra":1}""",
            )
        assertEquals(JobEventKind.Unknown, event.kind)
        assertEquals(Instant.parse("2026-12-17T04:30:00.1234567Z"), event.at)
        val job = garageJson.decodeFromString<JobDetailDto>(JOB.replace("\"InProgress\"", "\"OnHold\""))
        assertEquals(JobWorkStatus.Unknown, job.workStatus)
        assertEquals(35, JobEventKind.entries.size - 1)
    }

    companion object {
        val JOB =
            """
            {"id":"j1","jobNumber":"J-0001","mode":"Standalone","workStatus":"InProgress","delayReason":"WaitingForParts",
            "revision":8,"customerId":"c1","vehicleId":"v1","customerName":"Ravi","customerPhone":"98450 00000",
            "registrationNumber":"KA01AB1234","openedAt":"2026-12-16T09:00:00+00:00","updatedAt":"2026-12-17T09:00:00+00:00",
            "expectedHandover":"2026-12-20","timeZone":"Asia/Kolkata","intake":{"odometerKm":42000,"fuelLevel":4},
            "assignee":null,"notes":[],"allowedStatuses":["WorkComplete","Cancelled"]}
            """.trimIndent()
    }

    @Test
    fun commandsNeverReuseAConnectionThatMayHaveDied() =
        runTest {
            withServer { server, api ->
                repeat(5) {
                    server.enqueue(
                        MockResponse
                            .Builder()
                            .code(200)
                            .body("{}")
                            .build(),
                    )
                }
                api.get<JsonObject>("jobs", "t")
                api.send<JsonObject>(Verb.Post, "auth/refresh", null, JsonObject(emptyMap()))
                api.send<JsonObject>(Verb.Post, "auth/refresh", null, JsonObject(emptyMap()))
                api.send<JsonObject>(Verb.Patch, "jobs/1/intake", "t", JsonObject(emptyMap()))
                api.get<JsonObject>("jobs", "t")
                val positions = List(5) { server.takeRequest().exchangeIndex }
                assertEquals(listOf(0, 0, 0, 0, 1), positions)
            }
        }
}

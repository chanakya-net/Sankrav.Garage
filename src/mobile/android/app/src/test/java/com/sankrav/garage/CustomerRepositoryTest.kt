package com.sankrav.garage

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.EmailChange
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.SessionState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.jsonObject
import mockwebserver3.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

internal class CustomerRepositoryTest {
    @Test
    fun emailUnchangedClearAndReplaceDifferOnTheWire() =
        runTest {
            val server = MockWebServer()
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            server.start()
            try {
                val customer = """{"id":"c1","name":"Ravi","phone":"98450","createdAt":"2026-12-17T10:00:00+00:00","vehicles":[]}"""
                repeat(3) { server.enqueue(json(200, customer)) }
                val api = GarageApi(server.url("/api/").toString(), "test")
                val session = SessionCoordinator(api, FakeSecretStore(), scope)
                session.install(garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a1", "r1", "s1")))
                val workspace = (session.state.value as SessionState.Active).workspace
                val customers = CustomerRepository(api, session)
                val changes = listOf(EmailChange.Unchanged, EmailChange.Clear, EmailChange.Replace(" ravi@example.test "))
                for ((index, change) in changes.withIndex()) {
                    customers.update(workspace, "c1", " Ravi ", "98450", change, messagesAllowed = index != 1)
                }
                val bodies = List(3) { garageJson.parseToJsonElement(server.takeRequest().body!!.utf8()).jsonObject }
                assertFalse("email" in bodies[0])
                assertEquals(JsonNull, bodies[1]["email"])
                assertEquals("\"ravi@example.test\"", bodies[2]["email"].toString())
                assertEquals("\"Ravi\"", bodies[0]["name"].toString())
                assertEquals(listOf("true", "false", "true"), bodies.map { it["messagesAllowed"].toString() })
            } finally {
                scope.cancel()
                server.close()
            }
        }
}

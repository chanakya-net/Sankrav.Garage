package com.sankrav.garage

import com.sankrav.garage.IntakeFixture.Companion.MEENA
import com.sankrav.garage.IntakeFixture.Companion.RAVI
import com.sankrav.garage.IntakeFixture.Companion.customer
import com.sankrav.garage.IntakeFixture.Companion.dropped
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.customers.CustomerEditor
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerResult
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.FuelType
import com.sankrav.garage.core.customers.UNCONFIRMED
import com.sankrav.garage.core.customers.VehicleForm
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CopyOnWriteArrayList

internal class CustomerEditorTest {
    private class Harness(
        val fixture: IntakeFixture,
    ) : AutoCloseable {
        val scope = CoroutineScope(SupervisorJob() + fixture.main)
        val sheet = MutableStateFlow<CustomerSheet?>(null)
        val results = CopyOnWriteArrayList<CustomerResult>()
        val editor = CustomerEditor(fixture.customers, fixture.workspace, scope, sheet) { results += it }

        fun <T> run(block: CustomerEditor.() -> T): T = fixture.onMain { editor.block() }

        fun awaitResult(): CustomerResult {
            sheet.await { it == null }
            // finish closes the sheet immediately before invoking the result callback on main.
            return fixture.onMain { results.last() }
        }

        override fun close() = scope.cancel()
    }

    private fun editorTest(block: (Harness, IntakeFixture) -> Unit) =
        IntakeFixture().use { fixture -> Harness(fixture).use { block(it, fixture) } }

    private fun Harness.newCustomer(
        name: String,
        phone: String,
    ) = run {
        newCustomer()
        changeCustomer(CustomerForm(name = name, phone = phone))
        saveCustomer()
    }

    @Test
    fun sharedPhoneNeedsAnExplicitChoiceBeforeCreating() =
        editorTest { harness, fixture ->
            harness.newCustomer("Kiran", "098450-00000")
            val choice = harness.sheet.await { (it as? CustomerSheet.NewCustomer)?.matches != null } as CustomerSheet.NewCustomer
            assertEquals(listOf("c1", "c2"), choice.matches!!.map { it.id })
            assertEquals(
                "search=9845000000",
                fixture.routes.requests
                    .single()
                    .url.encodedQuery,
            )
            assertEquals(0, fixture.count("POST /api/customers"))
            harness.run { createAnyway() }
            val created = harness.awaitResult() as CustomerResult.Created
            assertEquals("c3", created.customer.id)
            assertEquals(1, fixture.count("POST /api/customers"))
            val body = garageJson.parseToJsonElement(fixture.bodies("POST /api/customers").single()).jsonObject
            assertEquals("\"098450-00000\"", body["phone"].toString())
        }

    @Test
    fun choosingAnExistingCustomerNeverCreatesOne() =
        editorTest { harness, fixture ->
            harness.newCustomer("Meena", "9845000000")
            harness.sheet.await { (it as? CustomerSheet.NewCustomer)?.matches != null }
            harness.run { useCustomer(customer(MEENA)) }
            assertEquals("c2", (harness.awaitResult() as CustomerResult.Chosen).customer.id)
            assertEquals(0, fixture.count("POST /api/customers"))
        }

    @Test
    fun uniquePhoneCreatesStraightAway() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            harness.newCustomer("Kiran", "9000011111")
            assertTrue(harness.awaitResult() is CustomerResult.Created)
            assertEquals(1, fixture.count("POST /api/customers"))
        }

    @Test
    fun unconfirmedCreateSearchesAgainInsteadOfResending() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            fixture.overrides["POST /api/customers"] = {
                fixture.customersBody = "[${IntakeFixture.KIRAN}]"
                dropped()
            }
            harness.newCustomer("Kiran", "9845000000")
            val after = harness.sheet.await { it?.notice == UNCONFIRMED && !it.busy } as CustomerSheet.NewCustomer
            assertEquals(listOf("c3"), after.matches?.map { it.id })
            assertEquals(1, fixture.count("POST /api/customers"))
            assertEquals(2, fixture.count("GET /api/customers"))
            harness.run { useCustomer(after.matches!!.single()) }
            assertTrue(harness.awaitResult() is CustomerResult.Chosen)
            assertEquals(1, fixture.count("POST /api/customers"))
        }

    @Test
    fun invalidCustomerIsNotSent() =
        editorTest { harness, fixture ->
            harness.run {
                newCustomer()
                changeCustomer(CustomerForm(name = " ", phone = "abc", email = "ravi@"))
                saveCustomer()
            }
            val sheet = harness.sheet.value as CustomerSheet.NewCustomer
            assertEquals(TextValue.Resource(R.string.error_customer_invalid_name), sheet.errors.name)
            assertEquals(TextValue.Resource(R.string.error_customer_invalid_phone), sheet.errors.phone)
            assertEquals(TextValue.Resource(R.string.error_invalid_email), sheet.errors.email)
            assertFalse(sheet.busy)
            assertTrue(fixture.routes.requests.isEmpty())
        }

    @Test
    fun emailUnchangedClearedAndReplacedThroughTheSheet() =
        editorTest { harness, fixture ->
            val ravi = customer(RAVI)
            val emails = listOf("Ravi@Example.test ", "", "ravi.k@example.test")
            for (email in emails) {
                harness.run {
                    editCustomer(ravi)
                    changeCustomer(CustomerForm(" Ravi Kumar ", ravi.phone, email))
                    saveEdit()
                }
                assertTrue(harness.awaitResult() is CustomerResult.Updated)
            }
            val bodies = fixture.bodies("PATCH /api/customers/c1").map { garageJson.parseToJsonElement(it).jsonObject }
            assertEquals(3, bodies.size)
            assertFalse("email" in bodies[0])
            assertEquals(JsonNull, bodies[1]["email"])
            assertEquals("\"ravi.k@example.test\"", bodies[2]["email"].toString())
            assertEquals("\"Ravi Kumar\"", bodies[0]["name"].toString())
        }

    @Test
    fun messagesStartAllowedOnEveryNewFormAndTheChoiceIsSent() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            harness.run {
                newCustomer()
                changeCustomer(CustomerForm("Kiran", "9000011111", messagesAllowed = false))
                dismiss()
                newCustomer()
            }
            assertTrue((harness.sheet.value as CustomerSheet.NewCustomer).form.messagesAllowed)
            for (allowed in listOf(true, false)) {
                harness.run {
                    newCustomer()
                    changeCustomer(CustomerForm("Kiran", "9000011111", messagesAllowed = allowed))
                    saveCustomer()
                }
                assertTrue(harness.awaitResult() is CustomerResult.Created)
            }
            assertEquals(listOf("true", "false"), fixture.answers("POST /api/customers"))
        }

    @Test
    fun editShowsTheSavedAnswerAndSendsItOnlyOnSave() =
        editorTest { harness, fixture ->
            val ravi = customer(RAVI)
            assertNull(ravi.messagesAllowed)
            for (saved in listOf(null, false, true)) {
                harness.run { editCustomer(ravi.copy(messagesAllowed = saved)) }
                assertEquals(saved ?: true, (harness.sheet.value as CustomerSheet.EditCustomer).form.messagesAllowed)
                harness.run { dismiss() }
            }
            assertTrue(fixture.routes.requests.isEmpty())
            for (saved in listOf(null, false)) {
                harness.run {
                    editCustomer(ravi.copy(messagesAllowed = saved))
                    saveEdit()
                }
                assertTrue(harness.awaitResult() is CustomerResult.Updated)
            }
            assertEquals(listOf("true", "false"), fixture.answers("PATCH /api/customers/c1"))
        }

    @Test
    fun anUnconfirmedEditIsSavedOnlyWhenTheServerHasTheAnswer() =
        editorTest { harness, fixture ->
            val stored =
                """{"id":"c1","name":"Ravi","phone":"+919845000000","createdAt":"2026-12-01T10:00:00+00:00",
                "messagesAllowed":true}"""
            val ravi = customer(stored)
            fixture.customersBody = "[$stored]"
            fixture.overrides["PATCH /api/customers/c1"] = { dropped() }
            harness.run {
                editCustomer(ravi)
                changeCustomer(CustomerForm(ravi.name, ravi.phone, messagesAllowed = false))
                saveEdit()
            }
            val sheet = harness.sheet.await { it?.notice == UNCONFIRMED && !it.busy } as CustomerSheet.EditCustomer
            assertFalse(sheet.form.messagesAllowed)
            fixture.customersBody = "[" + stored.replace("true", "false") + "]"
            harness.run { saveEdit() }
            assertEquals(false, (harness.awaitResult() as CustomerResult.Updated).customer.messagesAllowed)
        }

    private fun IntakeFixture.answers(route: String) =
        bodies(route).map { garageJson.parseToJsonElement(it).jsonObject["messagesAllowed"].toString() }

    @Test
    fun vehicleForAMissingCustomerShowsTheServerReason() =
        editorTest { harness, fixture ->
            fixture.overrides["POST /api/vehicles"] = { json(404, """{"status":404,"code":"Customer.NotFound"}""") }
            harness.run {
                newVehicle(customer(MEENA))
                changeVehicle(VehicleForm(registration = "ka 05 ef 9999", fuelType = FuelType.Electric))
                saveVehicle()
            }
            val sheet = harness.sheet.await { it?.notice != null } as CustomerSheet.NewVehicle
            assertEquals(TextValue.Resource(R.string.error_customer_not_found), sheet.notice)
            assertFalse(sheet.busy)
            val body = garageJson.parseToJsonElement(fixture.bodies("POST /api/vehicles").single()).jsonObject
            assertEquals("\"KA 05 EF 9999\"", body["registrationNumber"].toString())
            assertEquals("\"electric\"", body["fuelType"].toString())
            assertEquals("\"c2\"", body["customerId"].toString())
        }

    @Test
    fun blankRegistrationIsNotSent() =
        editorTest { harness, fixture ->
            harness.run {
                newVehicle(customer(MEENA))
                changeVehicle(VehicleForm(registration = " - "))
                saveVehicle()
            }
            val sheet = harness.sheet.value as CustomerSheet.NewVehicle
            assertNotNull(sheet.errors.registration)
            assertEquals(0, fixture.count("POST /api/vehicles"))
        }

    @Test
    fun unconfirmedVehicleOffersTheSavedOneInsteadOfResending() =
        editorTest { harness, fixture ->
            val meena = customer(MEENA)
            fixture.overrides["POST /api/vehicles"] = {
                fixture.customersBody = "[$MEENA_WITH_NEW]"
                dropped()
            }
            harness.run {
                newVehicle(meena)
                changeVehicle(VehicleForm(registration = "KA05EF9999"))
                saveVehicle()
            }
            val sheet = harness.sheet.await { it?.notice == UNCONFIRMED && !it.busy } as CustomerSheet.NewVehicle
            assertEquals(listOf("v9"), sheet.found.map { it.id })
            harness.run { useVehicle(sheet.found.single()) }
            val added = harness.awaitResult() as CustomerResult.VehicleAdded
            assertEquals("v9", added.vehicle.id)
            assertEquals(1, fixture.count("POST /api/vehicles"))
        }

    @Test
    fun movingAVehicleNamesBothOwners() =
        editorTest { harness, fixture ->
            val ravi = customer(RAVI)
            harness.run {
                editCustomer(ravi)
                moveVehicle(ravi.vehicles.single(), ravi)
                searchOwners("98450")
            }
            val sheet =
                harness.sheet.await {
                    (it as? CustomerSheet.MoveVehicle)?.owners?.isNotEmpty() == true
                } as CustomerSheet.MoveVehicle
            assertEquals(listOf("c2"), sheet.owners.map { it.id })
            harness.run { moveTo(sheet.owners.single()) }
            val moved = harness.awaitResult() as CustomerResult.VehicleMoved
            assertEquals("c1", moved.from.id)
            assertEquals("c2", moved.to.id)
            val body = garageJson.parseToJsonElement(fixture.bodies("PATCH /api/vehicles/v1").single()).jsonObject
            assertEquals("\"c2\"", body["customerId"].toString())
            assertEquals("\"KA01AB1234\"", body["registrationNumber"].toString())
        }

    @Test
    fun dismissingDuringASaveOnlyAsksForAReload() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            fixture.overrides["POST /api/customers"] = {
                Thread.sleep(SLOW_REPLY_MS)
                json(201, IntakeFixture.KIRAN)
            }
            harness.newCustomer("Kiran", "9000011111")
            awaitTrue { fixture.count("POST /api/customers") == 1 }
            harness.run { dismiss() }
            assertNull(harness.sheet.value)
            awaitTrue { harness.results.isNotEmpty() }
            assertEquals(listOf(CustomerResult.Changed), harness.results.toList())
        }

    @Test
    fun dismissingBeforeTheWriteSendsNothing() =
        editorTest { harness, fixture ->
            fixture.overrides["GET /api/customers"] = {
                Thread.sleep(SLOW_REPLY_MS)
                json(200, "[]")
            }
            harness.newCustomer("Kiran", "9000011111")
            harness.run { dismiss() }
            awaitTrue { fixture.count("GET /api/customers") == 1 }
            Thread.sleep(SLOW_REPLY_MS * 2)
            assertEquals(0, fixture.count("POST /api/customers"))
            assertTrue(harness.results.isEmpty())
        }

    private companion object {
        const val SLOW_REPLY_MS = 300L
        const val MEENA_WITH_NEW =
            """{"id":"c2","name":"Meena","phone":"9845000000","createdAt":"2026-12-02T10:00:00+00:00",
            "vehicles":[{"id":"v2","customerId":"c2","registrationNumber":"KA02CD5678"},
            {"id":"v9","customerId":"c2","registrationNumber":"KA 05 EF 9999"}]}"""
    }
}

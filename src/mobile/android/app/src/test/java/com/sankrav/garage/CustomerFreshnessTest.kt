package com.sankrav.garage

import com.sankrav.garage.IntakeFixture.Companion.KIRAN
import com.sankrav.garage.IntakeFixture.Companion.MEENA
import com.sankrav.garage.IntakeFixture.Companion.RAVI
import com.sankrav.garage.IntakeFixture.Companion.customer
import com.sankrav.garage.core.customers.CustomerEditor
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerResult
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.UNCONFIRMED
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeStep
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger

/**
 * Results must belong to the text on screen, and a server cooldown (Retry-After) must hold back the next request,
 * not only the button.
 */
internal class CustomerFreshnessTest {
    private class Harness(
        val fixture: IntakeFixture,
    ) : AutoCloseable {
        val scope = CoroutineScope(SupervisorJob() + fixture.main)
        val sheet = MutableStateFlow<CustomerSheet?>(null)
        val results = CopyOnWriteArrayList<CustomerResult>()
        val editor = CustomerEditor(fixture.customers, fixture.workspace, scope, sheet) { results += it }

        fun <T> run(block: CustomerEditor.() -> T): T = fixture.onMain { editor.block() }

        override fun close() = scope.cancel()
    }

    private fun editorTest(block: (Harness, IntakeFixture) -> Unit) =
        IntakeFixture().use { fixture -> Harness(fixture).use { block(it, fixture) } }

    private fun Harness.ownersFor(query: String): CustomerSheet.MoveVehicle {
        val ravi = customer(RAVI)
        run {
            moveVehicle(ravi.vehicles.single(), ravi)
            searchOwners(query)
        }
        return sheet.await { (it as? CustomerSheet.MoveVehicle)?.owners?.isNotEmpty() == true } as CustomerSheet.MoveVehicle
    }

    private fun Harness.saveNewCustomer() =
        run {
            newCustomer()
            changeCustomer(CustomerForm(name = "Kiran", phone = "9000011111"))
            saveCustomer()
        }

    @Test
    fun ownersFromAnObsoleteQueryCannotBeChosen() =
        editorTest { harness, fixture ->
            val meena = harness.ownersFor("98450").owners.single()
            fixture.overrides["GET /api/customers"] = {
                Thread.sleep(SLOW_MS)
                json(200, "[]")
            }
            harness.run {
                searchOwners("kiran")
                moveTo(meena)
            }
            assertTrue((harness.sheet.value as CustomerSheet.MoveVehicle).owners.isEmpty())
            Thread.sleep(SLOW_MS * 2)
            assertEquals(0, fixture.count("PATCH /api/vehicles/v1"))
        }

    @Test
    fun aLateOwnerReplyNeverFillsANewerQuery() =
        editorTest { harness, fixture ->
            val calls = AtomicInteger()
            fixture.overrides["GET /api/customers"] = {
                if (calls.getAndIncrement() == 0) {
                    Thread.sleep(SLOW_MS)
                    json(200, "[$MEENA]")
                } else {
                    json(500, """{"code":"Internal.Unexpected"}""")
                }
            }
            val ravi = customer(RAVI)
            harness.run {
                moveVehicle(ravi.vehicles.single(), ravi)
                searchOwners("98450")
            }
            awaitTrue { fixture.count("GET /api/customers") == 1 }
            harness.run { searchOwners("zz") }
            Thread.sleep(SLOW_MS * 2)
            val sheet = harness.sheet.value as CustomerSheet.MoveVehicle
            assertEquals("zz", sheet.query)
            assertTrue(sheet.owners.isEmpty())
            harness.run { moveTo(customer(MEENA)) }
            Thread.sleep(SETTLE_MS)
            assertEquals(0, fixture.count("PATCH /api/vehicles/v1"))
        }

    @Test
    fun sharedPhoneChoiceAcceptsOnlyListedCustomers() =
        editorTest { harness, _ ->
            harness.run {
                newCustomer()
                changeCustomer(CustomerForm(name = "Kiran", phone = "9845000000"))
                saveCustomer()
            }
            harness.sheet.await { (it as? CustomerSheet.NewCustomer)?.matches != null }
            harness.run { useCustomer(customer(KIRAN)) }
            assertTrue(harness.results.isEmpty())
            assertTrue(harness.sheet.value is CustomerSheet.NewCustomer)
        }

    @Test
    fun rateLimitedCreateWaitsForRetryAfter() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            fixture.overrides["POST /api/customers"] = { limited(429, "RateLimit.Exceeded") }
            harness.saveNewCustomer()
            val limited = harness.sheet.await { it?.notice != null && !it.busy } as CustomerSheet.NewCustomer
            assertEquals(TextValue.Resource(R.string.error_rate_limit_exceeded), limited.notice)
            harness.run {
                saveCustomer()
                createAnyway()
            }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, fixture.count("GET /api/customers"))
            assertEquals(1, fixture.count("POST /api/customers"))
            fixture.overrides.clear()
            Thread.sleep(COOLDOWN_MS)
            harness.run { saveCustomer() }
            assertTrue(harness.results.await() is CustomerResult.Created)
            assertEquals(2, fixture.count("POST /api/customers"))
        }

    @Test
    fun unavailableWithoutTheRateLimitCodeMayHaveSaved() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            fixture.overrides["POST /api/customers"] = { json(503, """{"code":"Internal.Unexpected"}""") }
            harness.saveNewCustomer()
            val sheet = harness.sheet.await { it?.notice != null && !it.busy }
            assertEquals(UNCONFIRMED, sheet?.notice)
            assertEquals(2, fixture.count("GET /api/customers"))
        }

    @Test
    fun rateLimitUnavailableIsDefinitiveAndCoolsDown() =
        editorTest { harness, fixture ->
            fixture.customersBody = "[]"
            fixture.overrides["POST /api/customers"] = { limited(503, "RateLimit.Unavailable") }
            harness.saveNewCustomer()
            val sheet = harness.sheet.await { it?.notice != null && !it.busy }
            assertEquals(TextValue.Resource(R.string.error_rate_limit_unavailable), sheet?.notice)
            harness.run { saveCustomer() }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, fixture.count("POST /api/customers"))
        }

    @Test
    fun rateLimitedMoveIsHeldBack() =
        editorTest { harness, fixture ->
            fixture.overrides["PATCH /api/vehicles/v1"] = { limited(429, "RateLimit.Exceeded") }
            val meena = harness.ownersFor("98450").owners.single()
            harness.run { moveTo(meena) }
            harness.sheet.await { it?.notice != null && !it.busy }
            harness.run { moveTo(meena) }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, fixture.count("PATCH /api/vehicles/v1"))
        }

    @Test
    fun obsoleteIntakeResultsCannotBePicked() =
        IntakeFixture().use { fixture ->
            val model = started(fixture)
            fixture.onMain { model.search("98450") }
            val ravi =
                model
                    .await { it.search.searched }
                    .search.results
                    .first { it.id == "c1" }
            fixture.overrides["GET /api/customers"] = {
                Thread.sleep(SLOW_MS)
                json(500, """{"code":"Internal.Unexpected"}""")
            }
            fixture.onMain {
                model.search("kiran")
                model.pick(ravi, ravi.vehicles.single())
            }
            assertTrue(
                model.state.value.search.results
                    .isEmpty(),
            )
            model.await { it.search.failure != null }
            fixture.onMain { model.pick(ravi, ravi.vehicles.single()) }
            Thread.sleep(SETTLE_MS)
            assertEquals(IntakeStep.Pick, model.state.value.step)
            assertNull(
                model.state.value.draft
                    ?.vehicleId,
            )
        }

    @Test
    fun rateLimitedSearchWaitsForRetryAfter() =
        IntakeFixture().use { fixture ->
            fixture.overrides["GET /api/customers"] = { limited(429, "RateLimit.Exceeded") }
            val model = started(fixture)
            fixture.onMain { model.search("98450") }
            model.await { it.search.failure != null }
            fixture.overrides.clear()
            fixture.onMain { model.retrySearch() }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, fixture.count("GET /api/customers"))
            assertTrue(
                model.state.value.search.results
                    .isEmpty(),
            )
            Thread.sleep(COOLDOWN_MS)
            fixture.onMain { model.retrySearch() }
            model.await { it.search.searched }
            assertEquals(2, fixture.count("GET /api/customers"))
        }

    private fun started(fixture: IntakeFixture): IntakeModel {
        val model = fixture.model()
        fixture.onMain { model.start(fixture.workspace) }
        model.await { !it.loading }
        return model
    }

    private fun limited(
        status: Int,
        code: String,
    ): MockResponse =
        json(status, """{"status":$status,"code":"$code"}""")
            .newBuilder()
            .addHeader("Retry-After", "1")
            .build()

    private fun <T> List<T>.await(): T {
        awaitTrue { isNotEmpty() }
        return last()
    }

    private companion object {
        const val SLOW_MS = 700L
        const val SETTLE_MS = 400L
        const val COOLDOWN_MS = 1_100L
    }
}

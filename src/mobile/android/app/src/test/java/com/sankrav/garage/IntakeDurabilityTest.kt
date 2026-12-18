package com.sankrav.garage

import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.toEntity
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeText
import com.sankrav.garage.features.intake.SubmitState
import kotlinx.coroutines.runBlocking
import mockwebserver3.MockResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * A draft rebuilt from an unresolved request after sign-out must become durable again under that request's key, and a
 * save that cannot land must be reported, never dropped. A server cooldown survives every rebuilt customer search.
 */
internal class IntakeDurabilityTest {
    private fun started(fixture: IntakeFixture): IntakeModel {
        val model = fixture.model()
        fixture.onMain { model.start(fixture.workspace) }
        model.await { !it.loading }
        return model
    }

    /** Leaves an uncertain Open job whose draft was then deleted by sign-out, as the reviewer reproduced. */
    private fun unresolvedAfterSignOut(fixture: IntakeFixture): String {
        val model = started(fixture)
        fixture.pickRavi(model)
        fixture.onMain { model.enterEstimate() }
        fixture.onMain { model.setText(IntakeText.Complaint, "Brakes") }
        fixture.dropNextJobReply.set(true)
        fixture.onMain { model.submit() }
        model.await { it.submit == SubmitState.Uncertain }
        runBlocking { LocalDataCleanup(fixture.drafts, fixture.operations).clearAccount(USER) }
        assertTrue(fixture.drafts.rows.isEmpty())
        return fixture.operations.rows.keys
            .single()
            .third
    }

    @Test
    fun recoveryMakesTheDraftDurableUnderTheUnresolvedKey() =
        IntakeFixture().use { fixture ->
            val key = unresolvedAfterSignOut(fixture)
            val back = started(fixture)
            assertEquals(
                key,
                back.state.value.draft
                    ?.requestKey,
            )
            awaitTrue { fixture.drafts.rows.size == 1 }
            assertEquals(
                key,
                fixture.drafts.rows.values
                    .single()
                    .requestKey,
            )
            assertEquals(
                "Brakes",
                fixture.drafts.rows.values
                    .single()
                    .complaint,
            )
        }

    @Test
    fun editsAfterARecoveredRequestIsRejectedAreSaved() =
        IntakeFixture().use { fixture ->
            unresolvedAfterSignOut(fixture)
            // The earlier attempt never claimed the key and the vehicle has since been deleted.
            fixture.overrides["POST /api/jobs"] = { json(404, """{"status":404,"code":"Vehicle.NotFound"}""") }
            val back = started(fixture)
            fixture.onMain { back.submit() }
            back.await { it.submit is SubmitState.Failed }
            assertTrue(fixture.operations.rows.isEmpty())
            fixture.onMain {
                back.setText(IntakeText.Complaint, "Brakes and clutch")
                back.flush()
            }
            awaitTrue {
                fixture.drafts.rows.values
                    .singleOrNull()
                    ?.complaint == "Brakes and clutch"
            }
        }

    @Test
    fun aSaveThatCannotLandIsReported() =
        IntakeFixture().use { fixture ->
            val model = started(fixture)
            fixture.pickRavi(model)
            awaitTrue { fixture.drafts.rows.size == 1 }
            fixture.drafts.rows.clear()
            fixture.onMain {
                model.setText(IntakeText.Complaint, "Noise")
                model.flush()
            }
            val reported = model.await { it.snack != null }
            assertEquals(TextValue.Resource(R.string.intake_draft_not_saved), reported.snack)
            assertEquals("Noise", reported.form.complaint)
            assertTrue(fixture.drafts.rows.isEmpty())
        }

    @Test
    fun restoringNeverBringsBackARetiredOrForeignDraft() =
        IntakeFixture().use { fixture ->
            val key = unresolvedAfterSignOut(fixture)
            val scope = fixture.workspace.scope
            val journal = fixture.journal()
            runBlocking {
                val foreign = IntakeDraft(scope, "other-key").toEntity()
                fixture.drafts.upsert(foreign)
                assertFalse(journal.restoreDraft(scope, IntakeDraft(scope, key).toEntity()))
                assertEquals(
                    "other-key",
                    fixture.drafts.rows.values
                        .single()
                        .requestKey,
                )
                fixture.drafts.rows.clear()
                journal.discard(scope, key)
                assertFalse(journal.restoreDraft(scope, IntakeDraft(scope, key).toEntity()))
                assertTrue(fixture.drafts.rows.isEmpty())
            }
        }

    @Test
    fun cooldownSurvivesAClearedQuery() =
        IntakeFixture().use { fixture ->
            fixture.overrides["GET /api/customers"] = { tooMany() }
            val model = started(fixture)
            fixture.onMain { model.search("98450") }
            model.await { it.search.failure != null }
            fixture.overrides.clear()
            fixture.onMain {
                model.search("")
                model.search("ravi")
            }
            Thread.sleep(SETTLE_MS)
            assertEquals(1, fixture.count("GET /api/customers"))
        }

    @Test
    fun cooldownSurvivesACreatedCustomer() =
        IntakeFixture().use { fixture ->
            fixture.overrides["GET /api/customers"] = { tooMany() }
            val model = started(fixture)
            fixture.onMain { model.search("98450") }
            model.await { it.search.failure != null }
            fixture.overrides.clear()
            fixture.customersBody = "[]"
            fixture.onMain {
                model.newCustomer()
                model.sheetHandler!!.changeCustomer(CustomerForm(name = "Kiran", phone = "9000011111"))
                model.sheetHandler!!.saveCustomer()
            }
            awaitTrue { fixture.count("POST /api/customers") == 1 }
            model.await { it.search.searched }
            val sent = fixture.count("GET /api/customers")
            fixture.onMain { model.search("ravi") }
            Thread.sleep(SETTLE_MS)
            assertEquals(sent, fixture.count("GET /api/customers"))
        }

    private fun tooMany(): MockResponse =
        json(429, """{"status":429,"code":"RateLimit.Exceeded"}""")
            .newBuilder()
            .addHeader("Retry-After", "120")
            .build()

    private companion object {
        const val SETTLE_MS = 800L
    }
}

package com.sankrav.garage

import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.OperationSummary
import com.sankrav.garage.core.db.PendingOperationEntity
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeForm
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeText
import com.sankrav.garage.features.intake.SubmitState
import com.sankrav.garage.features.intake.combineNotes
import com.sankrav.garage.features.intake.recordedReadings
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate
import java.util.Locale

/** A frozen intake keeps a sealed display summary, so staff can tell which car an unconfirmed job is for. */
internal class IntakeSummaryTest {
    private fun IntakeFixture.started(): IntakeModel {
        val model = model()
        onMain { model.start(workspace) }
        model.await { !it.loading }
        return model
    }

    private fun IntakeFixture.lostOpenThenSignOut() {
        val model = started()
        pickRavi(model)
        onMain { model.enterEstimate() }
        onMain { model.setText(IntakeText.Complaint, "Brakes squeal") }
        dropNextJobReply.set(true)
        onMain { model.submit() }
        model.await { it.submit == SubmitState.Uncertain }
        runBlocking { LocalDataCleanup(drafts, operations).clearAccount(USER) }
    }

    @Test
    fun signedOutReturnShowsTheVehicleAndCustomer() =
        IntakeFixture().use { fixture ->
            fixture.lostOpenThenSignOut()
            val payload =
                fixture.operations.rows.values
                    .single()
                    .payload
            assertFalse(payload.decodeToString().contains("Ravi"))
            val state = fixture.started().state.value
            val draft = state.draft!!
            assertEquals("KA01AB1234", draft.registrationNumber)
            assertEquals("Swift", draft.makeModel)
            assertEquals("Ravi", draft.customerName)
            assertEquals("+91 98450 00000", draft.customerPhone)
            assertFalse(state.unnamed)
        }

    @Test
    fun summaryNeverChangesTheSubmittedBody() {
        val scope = MemberScope(USER, WORKSHOP_A, MEMBER_A)
        val operations = FakeOperationDao()
        val journal = OperationJournal(operations, FakeDraftDao(), XorCipher(), FakeTransactor())
        val body = """{"requestKey":"k1","customerId":"c1","vehicleId":"v1"}"""
        var sent: String? = null
        val summary = OperationSummary("KA01AB1234", "Swift", "Ravi", "98450 00000")
        val operation = NewOperation("k1", CommandType.OpenJob, null, body, summary)
        assertThrows(SimulatedCrash::class.java) {
            runBlocking {
                journal.submit<Unit>(scope, operation, {
                    sent = it
                    throw SimulatedCrash()
                }, { true })
            }
        }
        assertEquals(body, sent)
        val entry = runBlocking { journal.entries(scope) }.single()
        assertEquals(body, entry.body)
        assertEquals(summary, entry.summary)
        assertEquals(body, runBlocking { journal.find(scope, "k1") }!!.body)
        assertNull(
            operations.rows.values
                .single()
                .targetId,
        )
    }

    @Test
    fun recordWrittenBeforeSummariesStillReadsAndSaysSoHonestly() =
        IntakeFixture().use { fixture ->
            val scope = fixture.workspace.scope
            val body =
                """
                {"requestKey":"old-key","customerId":"c1","vehicleId":"v1",
                 "intake":{"odometerKm":42100,"complaint":"Noise","requestedWork":"Inspect brakes"}}
                """.trimIndent()
            fixture.operations.rows[Triple(scope.ownerKey, scope.memberId, "old-key")] =
                PendingOperationEntity(
                    scope.ownerKey,
                    scope.memberId,
                    "old-key",
                    CommandType.OpenJob.name,
                    null,
                    XorCipher().seal(body.encodeToByteArray(), ByteArray(0)),
                    1L,
                    "Uncertain",
                )
            val state = fixture.started().state.value
            assertEquals(SubmitState.Uncertain, state.submit)
            assertEquals("42100", state.form.odometer)
            assertEquals("Noise", state.form.complaint)
            assertEquals("Inspect brakes", state.form.requestedWork)
            assertTrue(state.unnamed)
        }

    @Test
    fun editableNotesCombineWithoutDuplicatingOrTruncatingOldDrafts() {
        val old = IntakeForm(complaint = "Noise", requestedWork = "Check brakes")
        assertEquals(IntakeForm(complaint = "Noise\nCheck brakes"), old.combineNotes())
        assertEquals(IntakeForm(complaint = "Noise"), old.copy(requestedWork = "Noise").combineNotes())
        assertEquals(IntakeForm(complaint = "Check brakes"), old.copy(complaint = "").combineNotes())
        val full = old.copy(complaint = "a".repeat(IntakeForm.MAX_TEXT))
        assertEquals(full, full.combineNotes())
    }

    @Test
    fun frozenReadingsShowRecordedValuesAndSummariseBlanks() {
        val form = IntakeForm(odometer = "42100", fuel = 4, complaint = "Brakes squeal", handover = LocalDate.of(2026, 12, 24))
        val readings = recordedReadings(form, Locale.forLanguageTag("en-IN"))
        assertEquals(
            listOf(R.string.intake_odometer, R.string.intake_fuel, R.string.intake_complaint, R.string.intake_expected_handover),
            readings.recorded.map { it.first },
        )
        assertEquals(TextValue.Literal("Brakes squeal"), readings.recorded[2].second)
        assertEquals(listOf(R.string.intake_belongings, R.string.intake_existing_damage), readings.blank)
        assertTrue(recordedReadings(IntakeForm(), Locale.ROOT).recorded.isEmpty())
        val legacy = recordedReadings(form.copy(requestedWork = "Check brakes"), Locale.ROOT)
        assertTrue(R.string.intake_requested_work to TextValue.Literal("Check brakes") in legacy.recorded)
    }

    @Test
    fun frozenDraftIsNotCountedAsADraftThatSignOutDeletes() =
        IntakeFixture().use { fixture ->
            val model = fixture.started()
            fixture.pickRavi(model)
            fixture.onMain { model.enterEstimate() }
            fixture.dropNextJobReply.set(true)
            fixture.onMain { model.submit() }
            model.await { it.submit == SubmitState.Uncertain }
            awaitTrue { fixture.drafts.rows.isNotEmpty() }
            val work = runBlocking { LocalDataCleanup(fixture.drafts, fixture.operations).pendingWork(USER) }
            assertEquals(0, work.drafts)
            assertEquals(1, work.unresolvedOperations)
        }
}

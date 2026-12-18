package com.sankrav.garage

import com.sankrav.garage.IntakeFixture.Companion.RAVI
import com.sankrav.garage.IntakeFixture.Companion.customer
import com.sankrav.garage.core.api.JobIntakeDto
import com.sankrav.garage.core.api.JobRepository
import com.sankrav.garage.core.api.OpenJobRequest
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.IntakeOutcome
import com.sankrav.garage.core.db.LocalDataCleanup
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.PendingOperationEntity
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeStep
import com.sankrav.garage.features.intake.IntakeText
import com.sankrav.garage.features.intake.SubmitState
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** An unresolved Open job survives sign-out, switching and process death, and no second key is ever minted beside it. */
internal class IntakeRecoveryTest {
    private fun IntakeFixture.started(
        model: IntakeModel = model(),
        target: Workspace = workspace,
    ): IntakeModel {
        onMain { model.start(target) }
        model.await { !it.loading }
        return model
    }

    /** Opens a job whose reply is lost, then signs the adviser out: the draft goes, the record stays. */
    private fun IntakeFixture.lostOpenThenSignOut(): String {
        val model = started()
        pickRavi(model)
        onMain { model.enterEstimate() }
        onMain { model.setText(IntakeText.Complaint, "Brakes squeal") }
        dropNextJobReply.set(true)
        onMain { model.submit() }
        val key = model.await { it.submit == SubmitState.Uncertain }.draft!!.requestKey
        runBlocking { LocalDataCleanup(drafts, operations).clearAccount(USER) }
        assertTrue(drafts.rows.isEmpty())
        return key
    }

    private fun IntakeFixture.otherMember(): Workspace = workspace.copy(workshop = workspace.workshop.copy(memberId = "member-other"))

    private fun IntakeFixture.otherWorkshop(): Workspace =
        workspace.copy(workshop = workspace.workshop.copy(workshopId = WORKSHOP_B, memberId = MEMBER_B))

    @Test
    fun signedOutAdviserReturnsToTheSameFrozenJob() =
        IntakeFixture().use { fixture ->
            val key = fixture.lostOpenThenSignOut()
            runBlocking { fixture.journal().recoverInterrupted() }
            val back = fixture.started()
            val state = back.state.value
            assertTrue(state.frozen)
            assertEquals(key, state.draft!!.requestKey)
            assertEquals("v1", state.draft.vehicleId)
            assertEquals("Brakes squeal", state.form.complaint)
            assertEquals(IntakeStep.Details, state.step)
            fixture.onMain { back.submit() }
            back.await { it.finished != null }
            assertEquals(1, fixture.committed.size)
            assertEquals(setOf(key), fixture.committed.keys)
        }

    @Test
    fun switchingWorkshopAndBackKeepsItAndOthersNeverSeeIt() =
        IntakeFixture().use { fixture ->
            val key = fixture.lostOpenThenSignOut()
            val model = fixture.started()
            assertTrue(model.state.value.frozen)
            fixture.started(model, fixture.otherWorkshop())
            assertFalse(model.state.value.frozen)
            assertNull(model.state.value.draft)
            fixture.started(model, fixture.workspace)
            assertEquals(
                key,
                model.state.value.draft!!
                    .requestKey,
            )
            val stranger = fixture.started(target = fixture.otherMember())
            assertFalse(stranger.state.value.frozen)
            assertNull(stranger.state.value.draft)
        }

    @Test
    fun severalUnresolvedJobsAreReconciledOldestFirst() =
        IntakeFixture().use { fixture ->
            val first = fixture.lostOpenThenSignOut()
            // The stand-in server answers every job as Ravi's, so the second request is for the same vehicle.
            val second = OpenJobRequest("key-second", "c1", "v1", JobIntakeDto(complaint = "Second visit"))
            runBlocking {
                Thread.sleep(5)
                fixture.journal().submit(
                    fixture.workspace.scope,
                    NewOperation(second.requestKey, CommandType.OpenJob, null, JobRepository.freeze(second)),
                    send = { throw ProtocolFailure() },
                    accept = { true },
                )
            }
            val model = fixture.started()
            assertEquals(
                first,
                model.state.value.draft!!
                    .requestKey,
            )
            fixture.onMain { model.submit() }
            model.await { it.finished != null }
            val next = fixture.started()
            assertEquals(
                second.requestKey,
                next.state.value.draft!!
                    .requestKey,
            )
            assertEquals("Second visit", next.state.value.form.complaint)
            fixture.onMain { next.submit() }
            next.await { it.finished != null }
            assertEquals(setOf(first, second.requestKey), fixture.committed.keys)
        }

    @Test
    fun unreadableRecordBlocksNewIntakeUntilReviewed() =
        IntakeFixture().use { fixture ->
            val scope = fixture.workspace.scope
            fixture.operations.rows[Triple(scope.ownerKey, scope.memberId, "lost-key")] =
                PendingOperationEntity(
                    scope.ownerKey,
                    scope.memberId,
                    "lost-key",
                    CommandType.OpenJob.name,
                    null,
                    XorCipher().seal("not json".encodeToByteArray(), ByteArray(0)),
                    1L,
                    "Uncertain",
                )
            val model = fixture.started()
            assertTrue(model.state.value.frozen)
            assertFalse(model.state.value.canSubmit)
            val ravi = customer(RAVI)
            fixture.onMain { model.search("98450") }
            model.await { it.search.searched }
            fixture.onMain { model.pick(ravi, ravi.vehicles.single()) }
            Thread.sleep(200)
            assertEquals(0, fixture.count("POST /api/jobs"))
            assertEquals(
                "lost-key",
                model.state.value.draft!!
                    .requestKey,
            )
            assertEquals(SubmitState.Unverifiable(reviewed = false), model.state.value.submit)
            assertFalse(model.state.value.canStartOver)
            fixture.onMain {
                model.reviewReusedKey()
                model.startOver()
            }
            val fresh = model.await { it.draft?.requestKey != "lost-key" }
            assertFalse(fresh.frozen)
            assertTrue(fixture.operations.rows.isEmpty())
        }

    @Test
    fun noNewKeyBelowTheUiWhileOneIsUnresolved() =
        IntakeFixture().use { fixture ->
            val key = fixture.lostOpenThenSignOut()
            val scope = fixture.workspace.scope
            val store = fixture.store()
            assertEquals(key, runBlocking { store.open(scope) }.requestKey)
            assertNull(runBlocking { store.startOver(scope) })
            val sent = fixture.count("POST /api/jobs")
            val outcome =
                runBlocking {
                    fixture.submitter().submit(fixture.workspace, IntakeDraft(scope, "fresh-key", customerId = "c1", vehicleId = "v1"))
                }
            assertFalse(outcome is IntakeOutcome.Opened)
            assertEquals(sent, fixture.count("POST /api/jobs"))
        }
}

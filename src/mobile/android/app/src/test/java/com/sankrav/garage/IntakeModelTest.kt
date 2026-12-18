package com.sankrav.garage

import com.sankrav.garage.IntakeFixture.Companion.RAVI
import com.sankrav.garage.IntakeFixture.Companion.customer
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeFinished
import com.sankrav.garage.features.intake.IntakeForm
import com.sankrav.garage.features.intake.IntakeModel
import com.sankrav.garage.features.intake.IntakeStep
import com.sankrav.garage.features.intake.IntakeText
import com.sankrav.garage.features.intake.SubmitState
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

internal class IntakeModelTest {
    private fun intakeTest(block: (IntakeFixture) -> Unit) = IntakeFixture().use(block)

    private fun IntakeFixture.started(model: IntakeModel = model()): IntakeModel {
        onMain { model.start(workspace) }
        model.await { !it.loading }
        return model
    }

    private fun IntakeFixture.picked(model: IntakeModel): CustomerDto = pickRavi(model)

    @Test
    fun droppedReplyIsReplayedOnceAfterRecreation() =
        intakeTest { fixture ->
            val first = fixture.started()
            fixture.picked(first)
            fixture.onMain {
                first.setText(IntakeText.Complaint, "Brakes squeal")
                first.setFuel(4)
            }
            fixture.dropNextJobReply.set(true)
            fixture.onMain { first.enterEstimate() }
            fixture.onMain { first.submit() }
            first.await { it.submit == SubmitState.Uncertain }
            fixture.onMain {
                first.setText(IntakeText.Complaint, "Changed while unresolved")
                first.change()
                first.startOver()
            }
            val frozen = first.state.value
            assertEquals("Brakes squeal", frozen.form.complaint)
            assertEquals(IntakeStep.Details, frozen.step)
            assertFalse(frozen.canStartOver)
            assertEquals(1, fixture.committed.size)

            // Process death: a new journal recovers, a new model restores the uncertain request with edits frozen.
            runBlocking { fixture.journal().recoverInterrupted() }
            val second = fixture.started()
            val restored = second.state.value
            assertEquals(SubmitState.Uncertain, restored.submit)
            assertEquals(IntakeStep.Details, restored.step)
            assertEquals("Brakes squeal", restored.form.complaint)
            assertFalse(restored.canStartOver)

            fixture.onMain {
                second.submit()
                second.submit()
            }
            second.await { it.finished != null }
            assertEquals(IntakeFinished("j1"), fixture.onMain { second.takeFinished() })
            assertNull(fixture.onMain { second.takeFinished() })
            assertNull(fixture.onMain { first.takeFinished() })
            assertEquals(1, fixture.committed.size)
            val sent = fixture.bodies("POST /api/jobs")
            assertEquals(2, sent.size)
            assertEquals(sent[0], sent[1])
            assertTrue(fixture.drafts.rows.isEmpty())
            assertTrue(fixture.operations.rows.isEmpty())
        }

    @Test
    fun intakeStaysOpenWhileSendingAndKeepsItsJob() =
        intakeTest { fixture ->
            val release = CountDownLatch(1)
            fixture.overrides["POST /api/jobs"] = {
                release.await(RELEASE_SECONDS, TimeUnit.SECONDS)
                json(201, GarageApiTest.JOB)
            }
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain { model.enterEstimate() }
            fixture.onMain { model.submit() }
            model.await { it.submit == SubmitState.Sending }
            assertFalse(fixture.onMain { model.back() || model.leave() })
            release.countDown()
            model.await { it.finished != null }
            assertEquals("j1", fixture.onMain { model.takeFinished() }?.jobId)
            assertTrue(fixture.onMain { model.leave() })
        }

    @Test
    fun detailsAndPhotosNeverPostAndBackRetainsTheEstimate() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain {
                model.submit()
                model.next()
                assertEquals(IntakeStep.Photos, model.state.value.step)
                model.submit()
                model.next()
                assertEquals(IntakeStep.Estimate, model.state.value.step)
                model.submit()
                model.setEstimate("12.345")
                assertFalse(model.state.value.canSubmit)
                model.submit()
                model.setEstimate("1250.50")
                assertTrue(model.back())
                assertEquals(IntakeStep.Photos, model.state.value.step)
                assertFalse(model.state.value.canSubmit)
                model.next()
                assertEquals(125050L, model.state.value.form.amount)
                assertTrue(model.state.value.canSubmit)
            }
            assertEquals(0, fixture.count("POST /api/jobs"))
            fixture.onMain { model.submit() }
            model.await { it.finished != null }
            assertTrue(fixture.bodies("POST /api/jobs").single().contains("\"roughEstimatePaise\":125050"))
        }

    @Test
    fun doubleTapOpensOneJob() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain {
                model.enterEstimate()
                model.submit()
                model.submit()
            }
            model.await { it.finished != null }
            assertEquals(1, fixture.count("POST /api/jobs"))
            assertEquals("j1", fixture.onMain { model.takeFinished() }?.jobId)
            assertTrue(fixture.drafts.rows.isEmpty())
        }

    @Test
    fun reusedKeyWaitsForTheJobBookBeforeStartOver() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            val key =
                model.state.value.draft!!
                    .requestKey
            fixture.committed[key] = "{}"
            fixture.onMain { model.enterEstimate() }
            fixture.onMain { model.submit() }
            model.await { it.submit == SubmitState.KeyReused(reviewed = false) }
            fixture.onMain { model.startOver() }
            assertEquals(
                key,
                model.state.value.draft
                    ?.requestKey,
            )
            assertFalse(model.state.value.canStartOver)
            fixture.onMain {
                model.reviewReusedKey()
                model.startOver()
            }
            val fresh = model.await { it.draft?.requestKey != key }
            assertEquals(SubmitState.Idle, fresh.submit)
            assertFalse(fresh.selected)
            assertNotEquals(key, fresh.draft?.requestKey)
            assertTrue(fixture.operations.rows.isEmpty())
            assertEquals(1, fixture.count("POST /api/jobs"))
        }

    @Test
    fun editsAreSavedToTheDraftAndRestored() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain {
                model.setOdometer("43,210 km")
                model.setText(IntakeText.Belongings, "Umbrella")
                model.setHandover(LocalDate.of(2026, 12, 24))
                model.flush()
            }
            awaitTrue {
                fixture.drafts.rows.values
                    .singleOrNull()
                    ?.belongings == "Umbrella"
            }
            val stored =
                fixture.drafts.rows.values
                    .single()
            assertEquals("c1", stored.customerId)
            assertEquals(43_210, stored.odometerKm)
            assertEquals("2026-12-24", stored.expectedHandover)
            val again = fixture.started()
            val restored = again.state.value
            assertTrue(restored.restored)
            assertEquals(IntakeStep.Details, restored.step)
            assertEquals("43210", restored.form.odometer)
            assertEquals("Umbrella", restored.form.belongings)
        }

    @Test
    fun startOverDiscardsTheRestoredDraft() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain {
                model.setText(IntakeText.Complaint, "Noise")
                model.flush()
            }
            awaitTrue {
                fixture.drafts.rows.values
                    .singleOrNull()
                    ?.complaint == "Noise"
            }
            val key =
                model.state.value.draft!!
                    .requestKey
            val again = fixture.started()
            assertTrue(again.state.value.canStartOver)
            fixture.onMain { again.startOver() }
            val fresh = again.await { it.draft?.requestKey != key }
            assertFalse(fresh.restored)
            assertEquals(IntakeForm(), fresh.form)
            assertNull(
                fixture.drafts.rows.values
                    .single()
                    .complaint,
            )
        }

    @Test
    fun odometerWarnsBelowTheLastVisitAndKeepsSevenDigits() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain { model.setOdometer("41000") }
            assertEquals(42_000, model.state.value.odometerBelowLast)
            assertTrue(model.state.value.canAdvance)
            fixture.onMain { model.setOdometer("12345678") }
            assertEquals("41000", model.state.value.form.odometer)
            fixture.onMain { model.setOdometer("43000") }
            assertNull(model.state.value.odometerBelowLast)
        }

    @Test
    fun overlongTextBlocksOpenJob() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain { model.setText(IntakeText.ExistingDamage, "x".repeat(IntakeForm.MAX_TEXT) + "  ") }
            assertTrue(model.state.value.canAdvance)
            fixture.onMain { model.setText(IntakeText.ExistingDamage, "x".repeat(IntakeForm.MAX_TEXT + 1)) }
            assertFalse(model.state.value.canSubmit)
            fixture.onMain { model.submit() }
            assertEquals(SubmitState.Idle, model.state.value.submit)
            assertEquals(0, fixture.count("POST /api/jobs"))
        }

    @Test
    fun searchAtTheServerCapOffersRefinement() =
        intakeTest { fixture ->
            fixture.customersBody = (1..20).joinToString(",", "[", "]") { RAVI.replace("\"c1\"", "\"c$it\"") }
            val model = fixture.started()
            fixture.onMain { model.search("ravi") }
            val found = model.await { it.search.searched }
            assertEquals(20, found.search.results.size)
            assertTrue(found.search.capped)
            assertEquals(
                "search=ravi",
                fixture.routes.requests
                    .last()
                    .url.encodedQuery,
            )
        }

    @Test
    fun failedSearchIsAnErrorNotAnEmptyList() =
        intakeTest { fixture ->
            fixture.overrides["GET /api/customers"] = { json(500, """{"code":"Internal.Unexpected"}""") }
            val model = fixture.started()
            fixture.onMain { model.search("ravi") }
            val failed = model.await { it.search.failure != null }
            assertFalse(failed.search.searched)
            assertTrue(failed.search.results.isEmpty())
            fixture.overrides.clear()
            fixture.onMain { model.retrySearch() }
            assertEquals(
                2,
                model
                    .await { it.search.searched }
                    .search.results.size,
            )
        }

    @Test
    fun longSearchIsCutToOneHundredCharacters() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.onMain { model.search("a".repeat(150)) }
            assertEquals(100, model.state.value.search.query.length)
        }

    @Test
    fun resetDropsEveryTraceOfTheWorkspace() =
        intakeTest { fixture ->
            val model = fixture.started()
            fixture.picked(model)
            fixture.onMain { model.reset() }
            val cleared = model.state.value
            assertTrue(cleared.loading)
            assertNull(cleared.draft)
            assertNull(model.sheetHandler)
            fixture.onMain { model.start(fixture.workspace) }
            assertEquals(IntakeStep.Details, model.await { !it.loading }.step)
        }

    @Test
    fun customerEditUpdatesTheSelectionAndConfirmsOnce() =
        intakeTest { fixture ->
            val renamed = RAVI.replace("\"Ravi\"", "\"Ravi Kumar\"")
            fixture.overrides["PATCH /api/customers/c1"] = { json(200, renamed) }
            val model = fixture.started()
            val ravi = fixture.picked(model)
            fixture.onMain {
                model.editCustomer(ravi)
                model.sheetHandler!!.changeCustomer(CustomerForm("Ravi Kumar", ravi.phone, ravi.email.orEmpty()))
                model.sheetHandler!!.saveEdit()
            }
            val saved = model.await { it.snack != null }
            assertEquals("Ravi Kumar", saved.draft?.customerName)
            assertEquals(TextValue.Resource(R.string.intake_customer_saved), fixture.onMain { model.takeSnack() })
            assertNull(fixture.onMain { model.takeSnack() })
        }

    @Test
    fun movingTheSelectedVehicleFollowsItsNewOwner() =
        intakeTest { fixture ->
            val model = fixture.started()
            val ravi = fixture.picked(model)
            fixture.onMain {
                model.editCustomer(ravi)
                model.sheetHandler!!.moveVehicle(ravi.vehicles.single(), ravi)
                model.sheetHandler!!.searchOwners("98450")
            }
            val owners = model.sheet.await { (it as? CustomerSheet.MoveVehicle)?.ownersFor == "98450" } as CustomerSheet.MoveVehicle
            fixture.onMain { model.sheetHandler!!.moveTo(owners.owners.single { it.id == "c2" }) }
            val moved = model.await { it.snack != null }
            assertEquals("c2", moved.draft?.customerId)
            assertEquals("Meena", moved.draft?.customerName)
            assertEquals("v1", moved.draft?.vehicleId)
            assertEquals(
                TextValue.Resource(R.string.intake_vehicle_moved, listOf("KA 01 AB 1234", "Meena")),
                fixture.onMain { model.takeSnack() },
            )
        }

    private companion object {
        const val RELEASE_SECONDS = 10L
    }
}

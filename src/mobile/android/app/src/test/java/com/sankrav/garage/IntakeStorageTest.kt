package com.sankrav.garage

import com.sankrav.garage.IntakeFixture.Companion.RAVI
import com.sankrav.garage.IntakeFixture.Companion.customer
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.features.intake.IntakeStep
import com.sankrav.garage.features.intake.IntakeText
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** A full or failing disk shows a generic error in the intake and never discards what was typed. */
internal class IntakeStorageTest {
    private val generic = TextValue.Resource(R.string.error_generic)

    @Test
    fun failedLoadShowsAnErrorInsteadOfLoadingForever() =
        IntakeFixture().use { fixture ->
            fixture.drafts.failing = true
            val model = fixture.model()
            fixture.onMain { model.start(fixture.workspace) }
            val state = model.await { !it.loading }
            assertEquals(generic, state.snack)
            assertNull(state.draft)
        }

    @Test
    fun failedAutosaveKeepsTheTypedTextAndSavesLater() =
        IntakeFixture().use { fixture ->
            val model = fixture.model()
            fixture.onMain { model.start(fixture.workspace) }
            model.await { !it.loading }
            fixture.pickRavi(model)
            awaitTrue {
                fixture.drafts.rows.values
                    .singleOrNull()
                    ?.vehicleId == "v1"
            }
            fixture.drafts.failing = true
            fixture.onMain {
                model.setText(IntakeText.Complaint, "Brakes squeal")
                model.flush()
            }
            val failed = model.await { it.snack != null }
            assertEquals(generic, failed.snack)
            assertEquals("Brakes squeal", failed.form.complaint)
            fixture.drafts.failing = false
            fixture.onMain {
                model.takeSnack()
                model.flush()
            }
            awaitTrue {
                fixture.drafts.rows.values
                    .single()
                    .complaint == "Brakes squeal"
            }
        }
}

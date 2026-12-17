package com.sankrav.garage

import com.sankrav.garage.features.jobs.IntakeField
import com.sankrav.garage.features.jobs.IntakeForm
import com.sankrav.garage.features.jobs.IntakeValues
import com.sankrav.garage.features.jobs.JobChange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate

internal class IntakeEditTest {
    private val original = IntakeValues(odometerKm = 42_000, fuelLevel = 4, complaint = "Brakes squeak")

    @Test
    fun odometerAndTextFollowServerLimits() {
        val form = IntakeForm.of(original)
        assertTrue(form.valid)
        assertEquals(R.string.validation_odometer_range, form.copy(odometer = "10000000").odometerProblem?.message)
        assertNull(form.copy(odometer = "9999999").odometerProblem)
        assertNull(form.copy(odometer = "").values()?.odometerKm)
        assertFalse(form.copy(complaint = "a".repeat(2_001)).valid)
        assertTrue(form.copy(complaint = " " + "a".repeat(2_000) + " ").valid)
    }

    @Test
    fun lowerReadingWarnsButStillSaves() {
        val form = IntakeForm.of(original).copy(odometer = "40000")
        assertTrue(form.belowPrevious(41_000))
        assertFalse(form.belowPrevious(null))
        assertEquals(40_000, form.values()?.odometerKm)
    }

    @Test
    fun onlyChangedFieldsCountAsTheEdit() {
        val form = IntakeForm.of(original).copy(complaint = " Brakes squeak ", handover = LocalDate.parse("2026-12-22"))
        val change = JobChange.Intake(form.original, checkNotNull(form.values()))
        assertEquals(setOf(IntakeField.Handover), change.fields)
        val theirs = IntakeValues(odometerKm = 43_000, fuelLevel = 2, complaint = "Noise", belongings = "Umbrella")
        val merged = theirs.overlay(change.mine, change.fields)
        assertEquals(theirs.copy(handover = LocalDate.parse("2026-12-22")), merged)
    }
}

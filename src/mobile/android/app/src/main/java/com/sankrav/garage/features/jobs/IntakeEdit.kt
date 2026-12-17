package com.sankrav.garage.features.jobs

import androidx.annotation.StringRes
import com.sankrav.garage.R
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.JobIntakeDto
import com.sankrav.garage.core.text.FuelText
import com.sankrav.garage.core.text.IndianNumber
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.text.WorkshopDates
import java.time.LocalDate
import java.util.Locale

/** The intake fields a person can edit on Job Detail, in the order the form shows them. */
internal enum class IntakeField(
    @param:StringRes val label: Int,
) {
    Odometer(R.string.jobs_fields_odometer_km),
    Fuel(R.string.jobs_fields_fuel_level),
    Complaint(R.string.jobs_fields_complaint),
    RequestedWork(R.string.jobs_fields_requested_work),
    Belongings(R.string.jobs_fields_belongings),
    ExistingDamage(R.string.jobs_fields_existing_damage),
    Handover(R.string.jobs_fields_expected_handover),
}

/** Normalised intake as the server stores it: trimmed text, blanks as null. */
internal data class IntakeValues(
    val odometerKm: Int? = null,
    val fuelLevel: Int? = null,
    val complaint: String? = null,
    val requestedWork: String? = null,
    val belongings: String? = null,
    val existingDamage: String? = null,
    val handover: LocalDate? = null,
) {
    fun get(field: IntakeField): Any? =
        when (field) {
            IntakeField.Odometer -> odometerKm
            IntakeField.Fuel -> fuelLevel
            IntakeField.Complaint -> complaint
            IntakeField.RequestedWork -> requestedWork
            IntakeField.Belongings -> belongings
            IntakeField.ExistingDamage -> existingDamage
            IntakeField.Handover -> handover
        }

    /** Fields whose value differs from [other]. */
    fun changedFrom(other: IntakeValues): Set<IntakeField> = IntakeField.entries.filterTo(linkedSetOf()) { get(it) != other.get(it) }

    /** These values with only [fields] taken from [mine]; everything else (another person's edits) is kept. */
    fun overlay(
        mine: IntakeValues,
        fields: Set<IntakeField>,
    ): IntakeValues =
        IntakeValues(
            odometerKm = if (IntakeField.Odometer in fields) mine.odometerKm else odometerKm,
            fuelLevel = if (IntakeField.Fuel in fields) mine.fuelLevel else fuelLevel,
            complaint = if (IntakeField.Complaint in fields) mine.complaint else complaint,
            requestedWork = if (IntakeField.RequestedWork in fields) mine.requestedWork else requestedWork,
            belongings = if (IntakeField.Belongings in fields) mine.belongings else belongings,
            existingDamage = if (IntakeField.ExistingDamage in fields) mine.existingDamage else existingDamage,
            handover = if (IntakeField.Handover in fields) mine.handover else handover,
        )

    fun toDto() = JobIntakeDto(odometerKm, fuelLevel, complaint, requestedWork, belongings, existingDamage)

    /** The value in words, workshop-neutral (calendar dates carry no zone). */
    fun display(
        field: IntakeField,
        locale: Locale,
    ): TextValue {
        val value = get(field) ?: return TextValue.Resource(R.string.jobs_detail_not_recorded)
        return when (field) {
            IntakeField.Odometer -> TextValue.Resource(R.string.jobs_detail_odometer_value, listOf(IndianNumber.group(value.toString())))
            IntakeField.Fuel -> FuelText.label(value as Int)
            IntakeField.Handover -> TextValue.Literal(WorkshopDates.formatDate(value as LocalDate, locale))
            else -> TextValue.Literal(value.toString())
        }
    }

    companion object {
        fun of(job: JobDetailDto): IntakeValues =
            IntakeValues(
                odometerKm = job.intake.odometerKm,
                fuelLevel = job.intake.fuelLevel,
                complaint = clean(job.intake.complaint),
                requestedWork = clean(job.intake.requestedWork),
                belongings = clean(job.intake.belongings),
                existingDamage = clean(job.intake.existingDamage),
                handover = job.expectedHandover,
            )

        fun clean(text: String?): String? = text?.trim()?.takeIf { it.isNotEmpty() }
    }
}

/** A field problem: a compiled message and its preformatted arguments. */
internal data class FieldProblem(
    @param:StringRes val message: Int,
    val args: List<String> = emptyList(),
)

/**
 * The intake form while editing in place. [original] is the intake when editing began; only fields that differ
 * from it count as the person's change. Text stays as typed until saved.
 */
internal data class IntakeForm(
    val original: IntakeValues,
    val odometer: String,
    val fuel: Int?,
    val complaint: String,
    val requestedWork: String,
    val belongings: String,
    val existingDamage: String,
    val handover: LocalDate?,
) {
    val odometerProblem: FieldProblem?
        get() {
            val digits = odometer.trim()
            val reading = digits.toLongOrNull()
            val valid = digits.isEmpty() || (digits.all(Char::isDigit) && reading != null && reading <= MAX_ODOMETER_KM)
            val limit = IndianNumber.group(MAX_ODOMETER_KM.toString())
            return if (valid) null else FieldProblem(R.string.validation_odometer_range, listOf(limit))
        }

    fun textProblem(text: String): FieldProblem? {
        val limit = IndianNumber.group(MAX_TEXT.toString())
        return if (text.trim().length > MAX_TEXT) FieldProblem(R.string.validation_too_long, listOf(limit)) else null
    }

    val valid: Boolean
        get() = odometerProblem == null && listOf(complaint, requestedWork, belongings, existingDamage).all { textProblem(it) == null }

    /** The reading is lower than the vehicle's previous visit. A warning only: clusters get replaced. */
    fun belowPrevious(previousKm: Int?): Boolean {
        val reading = odometer.trim().toIntOrNull()
        return reading != null && previousKm != null && reading < previousKm
    }

    /** The normalised values, or null while a field is invalid. */
    fun values(): IntakeValues? =
        if (!valid) {
            null
        } else {
            IntakeValues(
                odometerKm = odometer.trim().toIntOrNull(),
                fuelLevel = fuel,
                complaint = IntakeValues.clean(complaint),
                requestedWork = IntakeValues.clean(requestedWork),
                belongings = IntakeValues.clean(belongings),
                existingDamage = IntakeValues.clean(existingDamage),
                handover = handover,
            )
        }

    companion object {
        const val MAX_ODOMETER_KM = 9_999_999
        const val MAX_TEXT = 2_000

        fun of(
            values: IntakeValues,
            original: IntakeValues = values,
        ) = IntakeForm(
            original = original,
            odometer = values.odometerKm?.toString().orEmpty(),
            fuel = values.fuelLevel,
            complaint = values.complaint.orEmpty(),
            requestedWork = values.requestedWork.orEmpty(),
            belongings = values.belongings.orEmpty(),
            existingDamage = values.existingDamage.orEmpty(),
            handover = values.handover,
        )
    }
}

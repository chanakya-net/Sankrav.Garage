package com.sankrav.garage.features.intake

import androidx.annotation.StringRes
import com.sankrav.garage.R
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.text.FuelText
import com.sankrav.garage.core.text.IndianNumber
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.text.WorkshopDates
import java.util.Locale

/** A frozen intake as the Intake tab shows a job: recorded readings with their labels, blank ones only named. */
internal data class RecordedReadings(
    val recorded: List<Pair<Int, TextValue>>,
    val blank: List<Int>,
)

internal fun recordedReadings(
    form: IntakeForm,
    locale: Locale,
): RecordedReadings {
    val rows =
        listOf(
            R.string.intake_odometer to
                form.odometerKm?.let { TextValue.Resource(R.string.jobs_detail_odometer_value, listOf(IndianNumber.group(it.toString()))) },
            R.string.intake_fuel to form.fuel?.let(FuelText::label),
        ) +
            IntakeText.entries.map { field ->
                textLabel(field) to
                    form
                        .text(field)
                        .trim()
                        .takeIf { it.isNotEmpty() }
                        ?.let(TextValue::Literal)
            } +
            listOf(R.string.intake_expected_handover to form.handover?.let { TextValue.Literal(WorkshopDates.formatDate(it, locale)) })
    val estimate = form.amount?.let { R.string.intake_rough_estimate to TextValue.Literal(MoneyMath.formatRupees(it)) }
    val recorded = listOfNotNull(estimate) + rows.mapNotNull { (label, value) -> value?.let { label to it } }
    val blank = rows.filter { it.second == null && it.first != R.string.intake_requested_work }.map { it.first }
    return RecordedReadings(recorded, blank)
}

@StringRes
internal fun textLabel(field: IntakeText): Int =
    when (field) {
        IntakeText.Complaint -> R.string.intake_complaint
        IntakeText.RequestedWork -> R.string.intake_requested_work
        IntakeText.Belongings -> R.string.intake_belongings
        IntakeText.ExistingDamage -> R.string.intake_existing_damage
    }

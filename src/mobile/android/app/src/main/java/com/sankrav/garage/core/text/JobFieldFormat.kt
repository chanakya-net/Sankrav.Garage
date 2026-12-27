package com.sankrav.garage.core.text

import com.sankrav.garage.R
import com.sankrav.garage.core.money.MoneyMath
import java.util.Locale

/** What a value needs to be rendered: language, the workshop time zone and whether prices may be shown. */
internal data class FormatContext(
    val locale: Locale,
    val timeZone: String?,
    val canSeePrices: Boolean,
)

/** Labels and values for job field changes, mirroring the web's job-field-format.ts. */
internal object JobFieldFormat {
    private val aliases: Map<String, String> =
        mapOf(
            "status" to "workStatus",
            "workstatus" to "workStatus",
            "delay" to "delayReason",
            "delayreason" to "delayReason",
            "assigneememberid" to "assignee",
            "assigneename" to "assignee",
            "assignedto" to "assignee",
            "odometer" to "odometerKm",
            "odometerkm" to "odometerKm",
            "fuel" to "fuelLevel",
            "fuellevel" to "fuelLevel",
            "requestedwork" to "requestedWork",
            "existingdamage" to "existingDamage",
            "expectedhandover" to "expectedHandover",
            "handover" to "expectedHandover",
            "customername" to "customerName",
            "registrationnumber" to "registrationNumber",
            "notebody" to "note",
            "body" to "note",
            "unitprice" to "unitPricePaise",
            "unitpricepaise" to "unitPricePaise",
            "reasonneeded" to "reasonNeeded",
            "impactifnotdone" to "impactIfNotDone",
            "pricechanged" to "priceChanged",
            "approvalrequest" to "approvalRequest",
            "differencereason" to "differenceReason",
            "externalbillnumber" to "externalBillNumber",
            "completedat" to "completedAt",
            "vehiclemovedin" to "vehicleMovedIn",
            "vehiclemovedout" to "vehicleMovedOut",
        )

    private val labels: Map<String, Int> =
        mapOf(
            "odometerKm" to R.string.jobs_fields_odometer_km,
            "fuelLevel" to R.string.jobs_fields_fuel_level,
            "complaint" to R.string.jobs_fields_complaint,
            "requestedWork" to R.string.jobs_fields_requested_work,
            "belongings" to R.string.jobs_fields_belongings,
            "existingDamage" to R.string.jobs_fields_existing_damage,
            "expectedHandover" to R.string.jobs_fields_expected_handover,
            "workStatus" to R.string.jobs_fields_work_status,
            "delayReason" to R.string.jobs_fields_delay_reason,
            "assignee" to R.string.jobs_fields_assignee,
            "customerName" to R.string.jobs_fields_customer_name,
            "registrationNumber" to R.string.jobs_fields_registration_number,
            "note" to R.string.jobs_fields_note,
            "jobNumber" to R.string.jobs_fields_job_number,
            "recipient" to R.string.jobs_fields_recipient,
            "endsAt" to R.string.jobs_fields_ends_at,
            "version" to R.string.jobs_fields_version,
            "days" to R.string.jobs_fields_days,
            "reason" to R.string.jobs_fields_reason,
            "method" to R.string.jobs_fields_method,
            "line" to R.string.jobs_fields_line,
            "quantity" to R.string.jobs_fields_quantity,
            "kind" to R.string.jobs_fields_kind,
            "description" to R.string.jobs_fields_description,
            "reasonNeeded" to R.string.jobs_fields_reason_needed,
            "impactIfNotDone" to R.string.jobs_fields_impact_if_not_done,
            "unit" to R.string.jobs_fields_unit,
            "unitPricePaise" to R.string.jobs_fields_unit_price_paise,
            "priceChanged" to R.string.jobs_fields_price_changed,
            "estimate" to R.string.jobs_fields_estimate,
            "approvalRequest" to R.string.jobs_fields_approval_request,
            "approval" to R.string.jobs_fields_approval,
            "differenceReason" to R.string.jobs_fields_difference_reason,
            "externalBillNumber" to R.string.jobs_fields_external_bill_number,
            "completedAt" to R.string.jobs_fields_completed_at,
            "name" to R.string.jobs_fields_name,
            "phone" to R.string.jobs_fields_phone,
            "email" to R.string.jobs_fields_email,
            "vehicleMovedIn" to R.string.jobs_fields_vehicle_moved_in,
            "vehicleMovedOut" to R.string.jobs_fields_vehicle_moved_out,
            "message" to R.string.jobs_fields_message,
            "messages" to R.string.jobs_fields_messages,
        )

    private val messages: Map<String, Int> =
        mapOf(
            "JobReceived" to R.string.jobs_messages_kind_job_received,
            "JobDelayed" to R.string.jobs_messages_kind_job_delayed,
            "VehicleReady" to R.string.jobs_messages_kind_vehicle_ready,
            "JobCancelled" to R.string.jobs_messages_kind_job_cancelled,
        )

    private val messagesAllowed: Map<String, Int> =
        mapOf(
            "yes" to R.string.jobs_messages_allowed_yes,
            "no" to R.string.jobs_messages_allowed_no,
        )

    private val lockReasons: Map<String, Int> =
        mapOf(
            "hourlyLimit" to R.string.documents_lock_reason_hourly_limit,
            "dailyLimit" to R.string.documents_lock_reason_daily_limit,
            "shortCodeLimit" to R.string.documents_lock_reason_short_code_limit,
        )

    private val methods: Map<String, Int> =
        mapOf(
            "share" to R.string.documents_share_method_share,
            "copy" to R.string.documents_share_method_copy,
            "whatsapp" to R.string.documents_share_method_whatsapp,
            "OnlineLink" to R.string.work_method_online_link,
            "Phone" to R.string.work_method_phone,
            "InPerson" to R.string.work_method_in_person,
            "Message" to R.string.work_method_message,
        )

    private val kinds: Map<String, Int> =
        mapOf(
            "Part" to R.string.work_kind_part,
            "Labour" to R.string.work_kind_labour,
        )

    private val decisions: Map<String, Int> =
        mapOf(
            "Approved" to R.string.work_decision_approved,
            "Declined" to R.string.work_decision_declined,
            "PartlyApproved" to R.string.work_decision_partly_approved,
        )

    /** Server field names may arrive as camelCase, PascalCase or dotted paths such as intake.complaint. */
    fun normalizeField(field: String): String {
        val last = field.substringAfterLast('.')
        return aliases[last.lowercase()] ?: last.replaceFirstChar { it.lowercaseChar() }
    }

    /** The field's label, or a safe generic label for a field this app does not know. */
    fun label(field: String): TextValue.Resource = TextValue.Resource(labels[normalizeField(field)] ?: R.string.jobs_history_unknown_field)

    fun isRedacted(field: String): Boolean = normalizeField(field) == "priceChanged"

    /** Human text for a raw value; empty and null both read as not recorded (an empty assignee as unassigned). */
    fun value(
        field: String,
        raw: String?,
        context: FormatContext,
    ): TextValue {
        val name = normalizeField(field)
        return when {
            name == "priceChanged" -> {
                TextValue.Resource(R.string.jobs_history_price_changed_hidden)
            }

            raw.isNullOrBlank() -> {
                TextValue.Resource(if (name == "assignee") R.string.jobs_unassigned else R.string.jobs_detail_not_recorded)
            }

            else -> {
                present(name, raw, context)
            }
        }
    }

    private fun present(
        name: String,
        raw: String,
        context: FormatContext,
    ): TextValue =
        when (name) {
            "workStatus" -> JobStatus.fromRaw(raw)?.let { TextValue.Resource(it.label) } ?: TextValue.Literal(raw)
            "delayReason" -> DelayReason.fromRaw(raw)?.let { TextValue.Resource(it.label) } ?: TextValue.Literal(raw)
            "fuelLevel" -> FuelText.step(raw.trim())
            "odometerKm" -> TextValue.Resource(R.string.jobs_detail_odometer_value, listOf(IndianNumber.group(raw)))
            "registrationNumber" -> TextValue.Literal(PlateFormat.format(raw))
            "jobNumber" -> TextValue.Literal(if (raw.startsWith("#")) raw else "#$raw")
            "expectedHandover" -> TextValue.Literal(WorkshopDates.formatCalendarDate(raw, context.locale))
            "endsAt", "completedAt" -> TextValue.Literal(WorkshopDates.formatCalendarDate(raw.take(DATE_LENGTH), context.locale))
            "reason" -> mapped(lockReasons, raw)
            else -> workValue(name, raw, context)
        }

    private fun workValue(
        name: String,
        raw: String,
        context: FormatContext,
    ): TextValue =
        when (name) {
            "method" -> mapped(methods, raw)
            "kind" -> mapped(kinds, raw)
            "approval" -> mapped(decisions, raw)
            "message" -> mapped(messages, raw)
            "messages" -> mapped(messagesAllowed, raw)
            "quantity" -> TextValue.Literal(MoneyMath.normalizeQuantity(raw) ?: raw)
            "unitPricePaise" -> price(raw, context)
            else -> TextValue.Literal(raw)
        }

    /** Rupees only for people allowed to see prices; for everyone else the amount stays hidden. */
    private fun price(
        raw: String,
        context: FormatContext,
    ): TextValue {
        val paise = raw.trim().toLongOrNull()
        return when {
            !context.canSeePrices -> TextValue.Resource(R.string.jobs_history_price_changed_hidden)
            paise == null -> TextValue.Literal(raw)
            else -> TextValue.Literal(MoneyMath.formatRupees(paise))
        }
    }

    private fun mapped(
        table: Map<String, Int>,
        raw: String,
    ): TextValue = table[raw]?.let { TextValue.Resource(it) } ?: TextValue.Literal(raw)

    private const val DATE_LENGTH = 10
}

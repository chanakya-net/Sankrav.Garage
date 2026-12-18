package com.sankrav.garage.features.intake

import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.customers.CustomerLimits
import com.sankrav.garage.core.customers.failureText
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.IntakeOutcome
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.text.TextValue
import java.time.Instant
import java.time.LocalDate

internal enum class IntakeStep {
    /** Screen 8: find or add the customer and vehicle. */
    Pick,

    Details,
    Photos,
    Estimate,
}

internal sealed interface SubmitState {
    data object Idle : SubmitState

    data object Sending : SubmitState

    /** The job may have opened. Edits stay frozen and Retry sends the identical request with the same key. */
    data object Uncertain : SubmitState

    /** Job.RequestKeyReused. Start over is offered only after the person has [reviewed] the Job Book. */
    data class KeyReused(
        val reviewed: Boolean,
    ) : SubmitState

    /**
     * A recorded Open job whose frozen request can no longer be read, so it cannot be replayed. The person checks the Job
     * Book; only after that ([reviewed]) may the record be discarded.
     */
    data class Unverifiable(
        val reviewed: Boolean,
    ) : SubmitState

    /** A definitive rejection: nothing was opened, so the person may correct and send again. */
    data class Failed(
        val message: TextValue,
    ) : SubmitState

    val frozen: Boolean
        get() = this == Sending || this == Uncertain || this is KeyReused || this is Unverifiable

    /** The person has checked the Job Book, so the record may go. */
    val reviewDone: Boolean
        get() = (this as? KeyReused)?.reviewed == true || (this as? Unverifiable)?.reviewed == true
}

/**
 * Customer search for [query]. [results] always belong to [query]. [failure] is a failed load, never shown as an empty
 * list; no search is sent before [retryAt], the server's Retry-After.
 */
internal data class CustomerSearch(
    val query: String = "",
    val results: List<CustomerDto> = emptyList(),
    val loading: Boolean = false,
    val failure: TextValue? = null,
    val searched: Boolean = false,
    val retryAt: Instant? = null,
) {
    /** True when the settled results for [query] list [vehicleId] under [customerId]. */
    fun lists(
        customerId: String,
        vehicleId: String,
    ): Boolean =
        searched && !loading && failure == null &&
            results.any { customer -> customer.id == customerId && customer.vehicles.any { it.id == vehicleId } }

    /** The server stops at 20 customers, so the list may be incomplete. */
    val capped: Boolean
        get() = results.size >= CustomerLimits.RESULTS
}

internal enum class IntakeText {
    Complaint,
    RequestedWork,
    Belongings,
    ExistingDamage,
}

/** The editable intake readings. Text is kept as typed; trimming happens when the request is built. */
internal data class IntakeForm(
    val odometer: String = "",
    val fuel: Int? = null,
    val complaint: String = "",
    val requestedWork: String = "",
    val belongings: String = "",
    val existingDamage: String = "",
    val handover: LocalDate? = null,
    val estimate: String = "",
) {
    val amount get() = MoneyMath.parseRupees(estimate)

    val odometerKm: Int?
        get() = odometer.toIntOrNull()

    val valid: Boolean
        get() = IntakeText.entries.none(::tooLong)

    fun text(field: IntakeText): String =
        when (field) {
            IntakeText.Complaint -> complaint
            IntakeText.RequestedWork -> requestedWork
            IntakeText.Belongings -> belongings
            IntakeText.ExistingDamage -> existingDamage
        }

    fun with(
        field: IntakeText,
        value: String,
    ): IntakeForm =
        when (field) {
            IntakeText.Complaint -> copy(complaint = value)
            IntakeText.RequestedWork -> copy(requestedWork = value)
            IntakeText.Belongings -> copy(belongings = value)
            IntakeText.ExistingDamage -> copy(existingDamage = value)
        }

    fun tooLong(field: IntakeText): Boolean = text(field).trim().length > MAX_TEXT

    /** Writes the readings into [draft], keeping its selection and request key. */
    fun applyTo(draft: IntakeDraft): IntakeDraft =
        draft.copy(
            odometerKm = odometerKm,
            fuelLevel = fuel,
            complaint = complaint.ifEmpty { null },
            requestedWork = requestedWork.ifEmpty { null },
            belongings = belongings.ifEmpty { null },
            existingDamage = existingDamage.ifEmpty { null },
            expectedHandover = handover,
            estimate = estimate,
        )

    val isEmpty: Boolean
        get() = this == IntakeForm()

    companion object {
        const val MAX_TEXT = 2_000

        /** Seven digits: 0 to 9,999,999 km. */
        const val ODOMETER_DIGITS = 7

        fun from(draft: IntakeDraft) =
            IntakeForm(
                odometer = draft.odometerKm?.toString().orEmpty(),
                fuel = draft.fuelLevel,
                complaint = draft.complaint.orEmpty(),
                requestedWork = draft.requestedWork.orEmpty(),
                belongings = draft.belongings.orEmpty(),
                existingDamage = draft.existingDamage.orEmpty(),
                handover = draft.expectedHandover,
                estimate = draft.estimate,
            )
    }
}

/**
 * Everything the intake screens render. [draft] carries the selected customer and vehicle snapshot and the request key;
 * [form] carries the readings. [finished] is a one-shot event taken by [IntakeModel.takeFinished].
 */
internal data class IntakeState(
    val loading: Boolean = true,
    val step: IntakeStep = IntakeStep.Pick,
    val draft: IntakeDraft? = null,
    val form: IntakeForm = IntakeForm(),
    val restored: Boolean = false,
    val submit: SubmitState = SubmitState.Idle,
    val search: CustomerSearch = CustomerSearch(),
    val finished: IntakeFinished? = null,
    val snack: TextValue? = null,
    /** The server's cooldown (Retry-After). Open job stays disabled, in the model as well as the button, until it passes. */
    val retryAt: Instant? = null,
) {
    val selected: Boolean
        get() = draft?.customerId != null && draft.vehicleId != null

    val frozen: Boolean
        get() = submit.frozen

    /** A frozen job recorded before summaries existed: neither vehicle nor customer is known on this phone. */
    val unnamed: Boolean
        get() = frozen && draft != null && draft.registrationNumber == null && draft.customerName == null

    /** Disabled while a submission is unresolved, which always takes precedence over the editable draft. */
    val canStartOver: Boolean
        get() = !loading && (!frozen || submit.reviewDone)

    val canAdvance get() = selected && form.valid && !frozen

    val canSubmit: Boolean
        get() =
            retryAt == null && selected &&
                (submit == SubmitState.Uncertain || (canAdvance && step == IntakeStep.Estimate && form.amount != null))

    /** The last recorded reading when the new one is lower; staff may still save. */
    val odometerBelowLast: Int?
        get() {
            val last = draft?.lastOdometerKm ?: return null
            val now = form.odometerKm ?: return null
            return last.takeIf { now < it }
        }
}

internal fun IntakeDraft.hasContent(): Boolean = customerId != null || vehicleId != null || !IntakeForm.from(this).isEmpty

/** Everything the intake screens can ask for. [IntakeModel] implements it; views only call it. */
internal interface IntakeActions {
    fun search(query: String)

    fun retrySearch()

    fun newCustomer()

    fun addVehicle(customer: CustomerDto)

    fun editCustomer(customer: CustomerDto)

    fun pick(
        customer: CustomerDto,
        vehicle: VehicleDto,
    )

    fun startOver()

    fun change()

    fun setOdometer(text: String)

    fun setFuel(level: Int?)

    fun setText(
        field: IntakeText,
        value: String,
    )

    fun setHandover(date: LocalDate?)

    fun next()

    fun setEstimate(value: String)

    fun submit()

    fun reviewReusedKey()
}

internal fun IntakeState.settled(outcome: IntakeOutcome): IntakeState =
    when (outcome) {
        is IntakeOutcome.Opened -> {
            // Same workspace, so the server's search cooldown still holds for the next intake.
            val search = CustomerSearch(retryAt = this.search.retryAt)
            IntakeState(loading = false, finished = IntakeFinished(outcome.job.id), search = search)
        }

        is IntakeOutcome.Uncertain -> {
            copy(step = IntakeStep.Details, submit = SubmitState.Uncertain, retryAt = outcome.retryAt)
        }

        is IntakeOutcome.Rejected -> {
            val submit =
                if (outcome.keyReused) {
                    SubmitState.KeyReused(
                        reviewed = false,
                    )
                } else {
                    SubmitState.Failed(failureText(outcome.failure))
                }
            copy(step = if (submit.frozen) IntakeStep.Details else this.step, submit = submit, retryAt = outcome.failure.retryAt)
        }

        IntakeOutcome.Incomplete, is IntakeOutcome.Blocked -> {
            copy(submit = SubmitState.Idle, step = IntakeStep.Pick)
        }
    }

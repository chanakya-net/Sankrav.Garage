package com.sankrav.garage.features.intake

import com.sankrav.garage.core.api.OpenJobRequest
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.IntakeSubmitter
import com.sankrav.garage.core.db.OperationState
import com.sankrav.garage.core.db.OperationSummary
import com.sankrav.garage.core.money.MoneyMath

/**
 * What the intake shows when it binds to a membership. An unresolved Open job always comes first, found in the journal
 * rather than through a draft, because sign-out deletes drafts but keeps the record: showing a fresh draft would mint a
 * new key and could open a second job. Its customer and vehicle come from the draft when it still exists, otherwise from
 * the summary sealed with the record; a record written before summaries says honestly that it is an earlier job.
 */
internal suspend fun recoverIntake(
    target: Workspace,
    drafts: IntakeDraftStore,
    submitter: IntakeSubmitter,
): IntakeState {
    val draft = drafts.load(target.scope)
    val head =
        submitter.unresolved(target).firstOrNull()
            ?: return IntakeState(
                loading = false,
                step = if (draft?.vehicleId != null) IntakeStep.Details else IntakeStep.Pick,
                draft = draft,
                form = draft?.let(IntakeForm::from)?.combineNotes() ?: IntakeForm(),
                restored = draft?.hasContent() == true,
            )
    val base = draft?.takeIf { it.requestKey == head.requestKey } ?: IntakeDraft(target.scope, head.requestKey)
    val shown = (head.request?.let(base::frozenAs) ?: base).named(head.summary)
    // Sign-out deleted the draft but kept the record: write the draft back under the record's key, so edits made once
    // the request is resolved (for example after a definitive rejection) are saved again. Never a second key.
    if (draft == null) submitter.restoreDraft(target, shown)
    val submit =
        when {
            head.request == null -> SubmitState.Unverifiable(reviewed = false)
            head.state == OperationState.Rejected -> SubmitState.KeyReused(reviewed = false)
            else -> SubmitState.Uncertain
        }
    return IntakeState(loading = false, step = IntakeStep.Details, draft = shown, form = IntakeForm.from(shown), submit = submit)
}

/** The frozen request is what will be replayed, so it wins over any later local edit. */
private fun IntakeDraft.frozenAs(request: OpenJobRequest): IntakeDraft {
    val keepSnapshot = customerId == request.customerId && vehicleId == request.vehicleId
    val base = if (keepSnapshot) this else IntakeDraft(scope, requestKey)
    val intake = request.intake
    return base.copy(
        customerId = request.customerId,
        vehicleId = request.vehicleId,
        odometerKm = intake?.odometerKm,
        fuelLevel = intake?.fuelLevel,
        complaint = intake?.complaint,
        requestedWork = intake?.requestedWork,
        belongings = intake?.belongings,
        existingDamage = intake?.existingDamage,
        estimate = MoneyMath.rupeesInput(intake?.roughEstimatePaise),
        expectedHandover = request.expectedHandover,
    )
}

/** Fills the vehicle and customer from the sealed summary where the draft no longer has them. */
private fun IntakeDraft.named(summary: OperationSummary?): IntakeDraft {
    if (summary == null) return this
    return copy(
        registrationNumber = registrationNumber ?: summary.registrationNumber,
        makeModel = makeModel ?: summary.makeModel,
        customerName = customerName ?: summary.customerName,
        customerPhone = customerPhone ?: summary.customerPhone,
    )
}

/** Only editable drafts may combine notes. Frozen submissions must always retain the exact request. */
internal fun IntakeForm.combineNotes(): IntakeForm {
    if (requestedWork.isBlank()) return this
    val notes = listOf(complaint, requestedWork).filterNot { it.isBlank() }.distinct().joinToString("\n")
    // Keep both fields editable when combining would put a valid draft over the server limit.
    return if (notes.trim().length <= IntakeForm.MAX_TEXT) copy(complaint = notes, requestedWork = "") else this
}

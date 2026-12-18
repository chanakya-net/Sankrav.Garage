package com.sankrav.garage.features.intake

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.sankrav.garage.R
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.customers.CustomerEditor
import com.sankrav.garage.core.customers.CustomerLimits
import com.sankrav.garage.core.customers.CustomerResult
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.CustomerSheetHandler
import com.sankrav.garage.core.customers.failureText
import com.sankrav.garage.core.db.IntakeDraftStore
import com.sankrav.garage.core.db.IntakeOutcome
import com.sankrav.garage.core.db.IntakeSubmitter
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.Clock
import java.time.Duration
import java.time.Instant
import java.time.LocalDate

/**
 * Owns one intake above the adaptive panes: the draft, the customer search, the customer sheets and the submission.
 * Every coroutine belongs to the current workspace and is cancelled with it; results are dropped unless the workspace
 * is still the one that started them. Folding, rotation and font changes only re-read [state].
 */
internal class IntakeModel(
    private val customers: CustomerRepository,
    private val drafts: IntakeDraftStore,
    private val submitter: IntakeSubmitter,
    private val clock: Clock = Clock.systemUTC(),
) : ViewModel(),
    IntakeActions {
    private val mutable = MutableStateFlow(IntakeState())
    val state: StateFlow<IntakeState> = mutable.asStateFlow()
    private val sheets = MutableStateFlow<CustomerSheet?>(null)
    val sheet: StateFlow<CustomerSheet?> = sheets.asStateFlow()

    private var workspace: Workspace? = null
    private var work: CoroutineScope? = null
    private var editor: CustomerEditor? = null
    private var searchJob: Job? = null
    private var saveJob: Job? = null
    private var dirty = false
    private val saving = Mutex()

    /** What the customer and vehicle sheets call, or null before [start]. */
    val sheetHandler: CustomerSheetHandler?
        get() = editor

    /** Binds the model to [workspace]. Repeating it for the same workspace does nothing, so recreation never reloads. */
    fun start(workspace: Workspace) {
        val current = this.workspace
        if (current != null && current.epoch == workspace.epoch && current.scope == workspace.scope) return
        reset()
        val scope = CoroutineScope(viewModelScope.coroutineContext + SupervisorJob(viewModelScope.coroutineContext[Job]))
        this.workspace = workspace
        work = scope
        editor = CustomerEditor(customers, workspace, scope, sheets, ::onCustomer)
        scope.launch { load(workspace) }
    }

    /** Drops every trace of the previous workspace. The shell calls this whenever the epoch changes. */
    fun reset() {
        work?.coroutineContext?.get(Job)?.cancel()
        work = null
        workspace = null
        editor = null
        searchJob = null
        saveJob = null
        dirty = false
        sheets.value = null
        mutable.value = IntakeState()
    }

    private suspend fun load(target: Workspace) {
        val recovered =
            try {
                recoverIntake(target, drafts, submitter)
            } catch (_: GarageFailure) {
                // A database error: show it rather than wait on a spinner. New intake stays possible only through the
                // draft store, which still refuses a fresh key beside an unresolved Open job.
                if (workspace === target) mutable.value = mutable.value.copy(loading = false, snack = LOCAL_FAILURE)
                return
            }
        if (workspace === target) mutable.value = recovered.copy(search = mutable.value.search, snack = mutable.value.snack)
    }

    override fun search(query: String) {
        val text = query.take(CustomerLimits.SEARCH)
        searchJob?.cancel()
        if (text.isBlank()) {
            mutable.value = mutable.value.copy(search = CustomerSearch(query = text, retryAt = mutable.value.search.retryAt))
            return
        }
        // Results belong to the query that found them: a new query clears them until its own reply arrives.
        val retryAt = mutable.value.search.retryAt
        mutable.value = mutable.value.copy(search = CustomerSearch(query = text, loading = true, retryAt = retryAt))
        searchJob = launch { target -> runSearch(target, text, debounce = true) }
    }

    /** Searches the same text again, after a failure or a change. Held back until the server's Retry-After passes. */
    override fun retrySearch() {
        val search = mutable.value.search
        if (search.query.isBlank() || coolingDown(search.retryAt)) return
        searchJob?.cancel()
        mutable.value = mutable.value.copy(search = CustomerSearch(query = search.query, loading = true))
        searchJob = launch { target -> runSearch(target, search.query, debounce = false) }
    }

    private suspend fun runSearch(
        target: Workspace,
        text: String,
        debounce: Boolean,
    ) {
        if (debounce) delay(SEARCH_DEBOUNCE_MS)
        waitFor(mutable.value.search.retryAt)
        val next =
            try {
                CustomerSearch(text, customers.search(target, text), searched = true)
            } catch (failure: GarageFailure) {
                CustomerSearch(text, failure = failureText(failure), retryAt = retryAtOf(failure))
            }
        if (workspace === target && mutable.value.search.query == text) mutable.value = mutable.value.copy(search = next)
    }

    override fun newCustomer() {
        editor?.newCustomer(mutable.value.search.query)
    }

    override fun addVehicle(customer: CustomerDto) {
        editor?.newVehicle(customer)
    }

    override fun editCustomer(customer: CustomerDto) {
        editor?.editCustomer(customer)
    }

    /** Tapping a vehicle selects it with its owner and continues to the intake details. */
    override fun pick(
        customer: CustomerDto,
        vehicle: VehicleDto,
    ) {
        val now = mutable.value
        if (now.loading || now.frozen || vehicle.customerId != customer.id) return
        // Only a vehicle listed by the settled search for the query on screen can be picked.
        if (!now.search.lists(customer.id, vehicle.id)) return
        launch { target ->
            val base =
                mutable.value.draft ?: try {
                    drafts.open(target.scope)
                } catch (_: GarageFailure) {
                    if (workspace === target) snack(LOCAL_FAILURE)
                    return@launch
                }
            if (workspace !== target || mutable.value.frozen) return@launch
            val draft =
                base.copy(
                    customerId = customer.id,
                    customerName = customer.name,
                    customerPhone = customer.phone,
                    vehicleId = vehicle.id,
                    registrationNumber = vehicle.registrationNumber,
                    makeModel = vehicle.makeModel,
                    lastOdometerKm = vehicle.lastOdometerKm,
                )
            mutable.value = mutable.value.copy(draft = draft, step = IntakeStep.Details, restored = false, submit = SubmitState.Idle)
            dirty = true
            persist()
        }
    }

    /** Odometer in whole kilometres: digits only, at most 9,999,999. */
    override fun setOdometer(text: String) {
        val digits = text.filter { it in '0'..'9' }
        if (digits.length > IntakeForm.ODOMETER_DIGITS) return
        edit { it.copy(odometer = digits) }
    }

    override fun setFuel(level: Int?) = edit { it.copy(fuel = level) }

    override fun setText(
        field: IntakeText,
        value: String,
    ) = edit { it.with(field, value) }

    override fun setHandover(date: LocalDate?) = edit { it.copy(handover = date) }

    private fun edit(change: (IntakeForm) -> IntakeForm) {
        val now = mutable.value
        if (now.frozen || now.draft == null) return
        val submit = if (now.submit is SubmitState.Failed) SubmitState.Idle else now.submit
        mutable.value = now.copy(form = change(now.form), restored = false, submit = submit)
        dirty = true
        saveJob?.cancel()
        saveJob =
            launch {
                delay(AUTOSAVE_DEBOUNCE_MS)
                persist()
            }
    }

    /** Saves any pending edit now: on step changes, when the app goes to the background and before leaving. */
    fun flush() {
        if (!dirty) return
        saveJob?.cancel()
        saveJob = launch { persist() }
    }

    private suspend fun persist() {
        saving.withLock {
            if (!dirty) return
            dirty = false
            val now = mutable.value
            val draft = now.draft ?: return
            if (now.frozen) return
            try {
                // False means no stored draft holds this key any more: the text stays on screen, but say so.
                if (!drafts.save(now.form.applyTo(draft)) && !mutable.value.frozen) snack(NOT_SAVED)
            } catch (_: GarageFailure) {
                // The typed text stays in the form and is saved again with the next edit or flush.
                dirty = true
                snack(LOCAL_FAILURE)
            }
        }
    }

    /** Back to customer and vehicle. Edits are kept; a frozen submission cannot change its vehicle. */
    override fun change() {
        if (mutable.value.frozen) return
        flush()
        mutable.value = mutable.value.copy(step = IntakeStep.Pick)
    }

    /**
     * Whether the task may close now. Never while a submission is on its way: its outcome, and the job it may open,
     * belong to this intake and must be shown here, not handed to the next New job.
     */
    fun leave(): Boolean {
        if (mutable.value.submit == SubmitState.Sending) return false
        flush()
        return true
    }

    /** System back: from the details to the picker. False when the intake itself should close, keeping the draft. */
    fun back(): Boolean {
        flush()
        if (mutable.value.step != IntakeStep.Details || mutable.value.frozen) return false
        mutable.value = mutable.value.copy(step = IntakeStep.Pick)
        return true
    }

    /** Discards the draft and mints a new request key. Waits while a submission is unresolved. */
    override fun startOver() {
        val now = mutable.value
        if (!now.canStartOver) return
        launch { target ->
            val draft = now.draft
            if (draft != null && now.submit.reviewDone && !submitter.dismissReusedKey(target, draft)) return@launch
            saveJob?.cancel()
            dirty = false
            val fresh =
                try {
                    drafts.startOver(target.scope)
                } catch (_: GarageFailure) {
                    snack(LOCAL_FAILURE)
                    null
                }
            if (workspace !== target) return@launch
            // Another unresolved Open job of this membership comes next; it is shown instead of a new draft.
            if (fresh == null) return@launch load(target)
            mutable.value = IntakeState(loading = false, draft = fresh, search = mutable.value.search)
        }
    }

    /** The person is going to check the Job Book after Job.RequestKeyReused; Start over becomes available. */
    override fun reviewReusedKey() {
        val now = mutable.value
        when (now.submit) {
            is SubmitState.KeyReused -> mutable.value = now.copy(submit = SubmitState.KeyReused(reviewed = true))
            is SubmitState.Unverifiable -> mutable.value = now.copy(submit = SubmitState.Unverifiable(reviewed = true))
            else -> Unit
        }
    }

    /** Opens the job, or retries the identical frozen request after an unconfirmed reply. A second tap is ignored. */
    override fun submit() {
        val now = mutable.value
        val base = now.draft
        // canSubmit includes the server cooldown, so a stale button or a repeated tap cannot send early.
        if (!now.canSubmit || base == null || now.retryAt?.isAfter(clock.instant()) == true) return
        mutable.value = now.copy(submit = SubmitState.Sending, restored = false)
        saveJob?.cancel()
        launch { target ->
            try {
                val draft = now.form.applyTo(base)
                val outcome =
                    try {
                        saving.withLock {
                            dirty = false
                            drafts.save(draft)
                        }
                        submitter.submit(target, draft)
                    } catch (failure: GarageFailure) {
                        // Local storage failed before anything was sent; the form is untouched.
                        if (workspace === target) mutable.value = mutable.value.copy(submit = SubmitState.Failed(failureText(failure)))
                        return@launch
                    }
                if (workspace !== target) return@launch
                if (outcome is IntakeOutcome.Blocked) load(target) else settle(outcome)
            } finally {
                // Cancelled mid-flight (workspace change): the journal already holds the request as uncertain.
                if (workspace === target && mutable.value.submit == SubmitState.Sending) {
                    mutable.value = mutable.value.copy(submit = SubmitState.Uncertain)
                }
            }
        }
    }

    private fun settle(outcome: IntakeOutcome) {
        val now = mutable.value
        mutable.value =
            when (outcome) {
                is IntakeOutcome.Opened -> {
                    // Same workspace, so the server's search cooldown still holds for the next intake.
                    val search = CustomerSearch(retryAt = now.search.retryAt)
                    IntakeState(loading = false, finished = IntakeFinished(outcome.job.id, guidedCapture = true), search = search)
                }

                is IntakeOutcome.Uncertain -> {
                    now.copy(submit = SubmitState.Uncertain, retryAt = outcome.retryAt)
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
                    now.copy(submit = submit, retryAt = outcome.failure.retryAt)
                }

                IntakeOutcome.Incomplete, is IntakeOutcome.Blocked -> {
                    now.copy(submit = SubmitState.Idle, step = IntakeStep.Pick)
                }
            }
        mutable.value.retryAt?.let(::cooldown)
        if (outcome is IntakeOutcome.Opened) {
            dirty = false
            saveJob?.cancel()
        }
    }

    /** Clears the server cooldown when it passes, which re-enables Open job. */
    private fun cooldown(until: Instant) {
        launch {
            delay(Duration.between(clock.instant(), until).toMillis().coerceAtLeast(0L))
            if (mutable.value.retryAt == until) mutable.value = mutable.value.copy(retryAt = null)
        }
    }

    /** Hands over the finish event once; later calls, including after recreation, return null. */
    fun takeFinished(): IntakeFinished? {
        val finished = mutable.value.finished ?: return null
        mutable.value = mutable.value.copy(finished = null)
        return finished
    }

    private fun onCustomer(result: CustomerResult) {
        when (result) {
            is CustomerResult.Chosen -> {
                show(result.customer, openVehicle = result.customer.vehicles.isEmpty())
            }

            is CustomerResult.Created -> {
                show(result.customer, openVehicle = true)
            }

            is CustomerResult.VehicleAdded -> {
                show(result.customer, openVehicle = false)
                pick(result.customer, result.vehicle)
            }

            is CustomerResult.Updated -> {
                replace(result.customer)
                adopt(result.customer, vehicleId = null)
                snack(TextValue.Resource(R.string.intake_customer_saved))
            }

            is CustomerResult.VehicleMoved -> {
                adopt(result.to, vehicleId = result.vehicle.id)
                refresh()
                val plate = PlateFormat.group(result.vehicle.registrationNumber)
                snack(TextValue.Resource(R.string.intake_vehicle_moved, listOf(plate, result.to.name)))
            }

            CustomerResult.Changed -> {
                refresh()
            }
        }
    }

    /** A write changed customers: the list on screen is stale, so clear it and search the same text again. */
    private fun refresh() {
        val text = mutable.value.search.query
        if (text.isBlank()) return
        searchJob?.cancel()
        mutable.value = mutable.value.copy(search = CustomerSearch(query = text, loading = true, retryAt = mutable.value.search.retryAt))
        searchJob = launch { target -> runSearch(target, text, debounce = false) }
    }

    private fun snack(message: TextValue) {
        mutable.value = mutable.value.copy(snack = message)
    }

    /** Clears [message] once shown, leaving a newer message in place. */
    fun snackShown(message: TextValue) {
        if (mutable.value.snack === message) mutable.value = mutable.value.copy(snack = null)
    }

    /** Hands over a confirmation for the snackbar once. */
    fun takeSnack(): TextValue? {
        val message = mutable.value.snack ?: return null
        mutable.value = mutable.value.copy(snack = null)
        return message
    }

    /** Lists [customer] alone under its phone number, as a search for it would. */
    private fun show(
        customer: CustomerDto,
        openVehicle: Boolean,
    ) {
        searchJob?.cancel()
        val retryAt = mutable.value.search.retryAt
        mutable.value = mutable.value.copy(search = CustomerSearch(customer.phone, listOf(customer), searched = true, retryAt = retryAt))
        if (openVehicle) editor?.newVehicle(customer)
    }

    private fun replace(customer: CustomerDto) {
        val search = mutable.value.search
        mutable.value =
            mutable.value.copy(search = search.copy(results = search.results.map { if (it.id == customer.id) customer else it }))
    }

    /** Keeps the selected snapshot true after an edit or a move, unless a frozen request already holds it. */
    private fun adopt(
        customer: CustomerDto,
        vehicleId: String?,
    ) {
        val now = mutable.value
        val draft = now.draft ?: return
        val ours = if (vehicleId == null) draft.customerId == customer.id else draft.vehicleId == vehicleId
        if (!ours || now.frozen) return
        mutable.value = now.copy(draft = draft.copy(customerId = customer.id, customerName = customer.name, customerPhone = customer.phone))
        dirty = true
        flush()
    }

    private fun launch(block: suspend (Workspace) -> Unit): Job? {
        val target = workspace ?: return null
        return work?.launch { if (workspace === target) block(target) }
    }

    private companion object {
        const val SEARCH_DEBOUNCE_MS = 300L
        const val AUTOSAVE_DEBOUNCE_MS = 400L
        val LOCAL_FAILURE: TextValue = TextValue.Resource(R.string.error_generic)
        val NOT_SAVED: TextValue = TextValue.Resource(R.string.intake_draft_not_saved)
    }
}

package com.sankrav.garage.core.customers

import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.EmailChange
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.api.coolingDown
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.TextValue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import java.time.Duration
import java.time.Instant

/**
 * The customer or vehicle sheet on screen. [busy] blocks a second tap; [notice] is a rejection or unconfirmed save;
 * nothing is sent again before [retryAt], the server's Retry-After.
 */
internal sealed interface CustomerSheet {
    val busy: Boolean
    val notice: TextValue?
    val retryAt: Instant?

    /** [matches] is non-null once a phone search found customers who share the number: the person must choose. */
    data class NewCustomer(
        val form: CustomerForm = CustomerForm(),
        val errors: CustomerErrors = CustomerErrors(),
        val matches: List<CustomerDto>? = null,
        override val busy: Boolean = false,
        override val notice: TextValue? = null,
        override val retryAt: Instant? = null,
    ) : CustomerSheet

    /** [found] lists vehicles the server holds after an unconfirmed save, so the person can pick instead of resending. */
    data class NewVehicle(
        val owner: CustomerDto,
        val form: VehicleForm = VehicleForm(),
        val errors: VehicleErrors = VehicleErrors(),
        val found: List<VehicleDto> = emptyList(),
        override val busy: Boolean = false,
        override val notice: TextValue? = null,
        override val retryAt: Instant? = null,
    ) : CustomerSheet

    data class EditCustomer(
        val customer: CustomerDto,
        val form: CustomerForm,
        val errors: CustomerErrors = CustomerErrors(),
        override val busy: Boolean = false,
        override val notice: TextValue? = null,
        override val retryAt: Instant? = null,
    ) : CustomerSheet

    data class MoveVehicle(
        val vehicle: VehicleDto,
        val from: CustomerDto,
        val query: String = "",
        val owners: List<CustomerDto> = emptyList(),
        val searching: Boolean = false,
        /** The query [owners] were found for; only those owners can be chosen while it is still the query shown. */
        val ownersFor: String? = null,
        override val busy: Boolean = false,
        override val notice: TextValue? = null,
        override val retryAt: Instant? = null,
    ) : CustomerSheet
}

/** What the sheets can ask for. [CustomerEditor] implements it; views only call it. */
internal interface CustomerSheetHandler {
    fun dismiss()

    fun changeCustomer(form: CustomerForm)

    fun changeVehicle(form: VehicleForm)

    fun saveCustomer()

    fun createAnyway()

    fun useCustomer(customer: CustomerDto)

    fun saveVehicle()

    fun useVehicle(vehicle: VehicleDto)

    fun saveEdit()

    fun moveVehicle(
        vehicle: VehicleDto,
        from: CustomerDto,
    )

    fun searchOwners(query: String)

    fun moveTo(owner: CustomerDto)
}

/**
 * Creates and edits customers and vehicles for one workspace. Writes are unkeyed, so an unconfirmed reply is never
 * resent blindly: the editor searches first and shows what the server holds. Shared phone numbers are never merged.
 * Every state change runs on [scope]'s dispatcher (the main thread for a ViewModel).
 */
internal class CustomerEditor(
    private val customers: CustomerRepository,
    private val workspace: Workspace,
    private val scope: CoroutineScope,
    private val sheet: MutableStateFlow<CustomerSheet?>,
    private val onResult: (CustomerResult) -> Unit,
) : CustomerSheetHandler {
    private val writes = CustomerSaves(customers, workspace)
    private var opened = 0L
    private var ownerSearch: Job? = null

    /** Opens the new customer sheet. Text that looks like a phone number fills Phone, anything else fills Name. */
    fun newCustomer(prefill: String = "") {
        val text = prefill.trim()
        val phone = text.isNotEmpty() && text.none { it.isLetter() }
        open(CustomerSheet.NewCustomer(CustomerForm(name = if (phone) "" else text, phone = if (phone) text else "")))
    }

    fun newVehicle(owner: CustomerDto) = open(CustomerSheet.NewVehicle(owner))

    fun editCustomer(customer: CustomerDto) {
        val form = CustomerForm(customer.name, customer.phone, customer.email.orEmpty(), customer.messagesAllowed ?: true)
        open(CustomerSheet.EditCustomer(customer, form))
    }

    override fun moveVehicle(
        vehicle: VehicleDto,
        from: CustomerDto,
    ) = open(CustomerSheet.MoveVehicle(vehicle, from))

    override fun dismiss() {
        opened++
        ownerSearch?.cancel()
        sheet.value = null
    }

    override fun changeCustomer(form: CustomerForm) {
        when (val now = sheet.value) {
            is CustomerSheet.NewCustomer -> if (!now.busy) sheet.value = now.copy(form = form, matches = null)
            is CustomerSheet.EditCustomer -> if (!now.busy) sheet.value = now.copy(form = form)
            else -> Unit
        }
    }

    override fun changeVehicle(form: VehicleForm) {
        val now = sheet.value as? CustomerSheet.NewVehicle ?: return
        if (!now.busy) sheet.value = now.copy(form = form, found = emptyList())
    }

    override fun saveCustomer() {
        val now = sheet.value as? CustomerSheet.NewCustomer ?: return
        if (held(now)) return
        val errors = CustomerRules.validate(now.form)
        sheet.value = now.copy(errors = errors, busy = !errors.any, notice = null)
        if (errors.any) return
        launch { token ->
            val form = now.form
            try {
                val found = writes.phoneMatches(form.phone)
                if (token != opened) return@launch
                if (found.complete && found.matches.isEmpty()) {
                    create(token, form)
                } else {
                    patch<CustomerSheet.NewCustomer>(token) { it.copy(matches = found.matches, busy = false) }
                }
            } catch (failure: GarageFailure) {
                patch<CustomerSheet.NewCustomer>(token) {
                    it.copy(busy = false, notice = failureText(failure), retryAt = retryAtOf(failure))
                }
            }
        }
    }

    override fun createAnyway() {
        val now = sheet.value as? CustomerSheet.NewCustomer ?: return
        if (held(now) || now.matches == null) return
        sheet.value = now.copy(busy = true, notice = null)
        launch { token -> create(token, now.form) }
    }

    override fun useCustomer(customer: CustomerDto) {
        val now = sheet.value as? CustomerSheet.NewCustomer ?: return
        // Only a customer the phone search actually listed can be chosen.
        val listed = now.matches?.firstOrNull { it.id == customer.id } ?: return
        if (!now.busy) finish(opened, CustomerResult.Chosen(listed))
    }

    override fun saveVehicle() {
        val now = sheet.value as? CustomerSheet.NewVehicle ?: return
        if (held(now)) return
        val errors = CustomerRules.validate(now.form)
        sheet.value = now.copy(errors = errors, busy = !errors.any, notice = null, found = emptyList())
        if (errors.any) return
        launch { token ->
            val form = now.form
            when (val result = writes.addVehicle(now.owner, form)) {
                is WriteResult.Saved -> {
                    finish(token, CustomerResult.VehicleAdded(now.owner.with(result.value), result.value))
                }

                is WriteResult.Rejected -> {
                    patch<CustomerSheet.NewVehicle>(token) { it.copy(busy = false, notice = result.message, retryAt = result.retryAt) }
                }

                WriteResult.Unconfirmed -> {
                    val found = writes.vehiclesLike(now.owner, form.registration)
                    patch<CustomerSheet.NewVehicle>(token) { it.copy(busy = false, notice = UNCONFIRMED, found = found) }
                }
            }
        }
    }

    override fun useVehicle(vehicle: VehicleDto) {
        val now = sheet.value as? CustomerSheet.NewVehicle ?: return
        if (!now.busy) finish(opened, CustomerResult.VehicleAdded(now.owner.with(vehicle), vehicle))
    }

    override fun saveEdit() {
        val now = sheet.value as? CustomerSheet.EditCustomer ?: return
        if (held(now)) return
        val errors = CustomerRules.validate(now.form)
        sheet.value = now.copy(errors = errors, busy = !errors.any, notice = null)
        if (errors.any) return
        launch { token ->
            val change = CustomerRules.emailChange(now.customer.email, now.form.email)
            when (val result = writes.update(now.customer, now.form, change)) {
                is WriteResult.Saved -> {
                    finish(token, CustomerResult.Updated(result.value))
                }

                is WriteResult.Rejected -> {
                    patch<CustomerSheet.EditCustomer>(token) { it.copy(busy = false, notice = result.message, retryAt = result.retryAt) }
                }

                WriteResult.Unconfirmed -> {
                    reconcileEdit(token, now, change)
                }
            }
        }
    }

    override fun searchOwners(query: String) {
        val now = sheet.value as? CustomerSheet.MoveVehicle ?: return
        if (now.busy) return
        val text = query.take(CustomerLimits.SEARCH)
        // Owners belong to the query that found them: a new query clears them until its own reply arrives.
        sheet.value = now.copy(query = text, searching = text.isNotBlank(), owners = emptyList(), ownersFor = null, notice = null)
        ownerSearch?.cancel()
        if (text.isBlank()) return
        val token = opened
        ownerSearch =
            scope.launch {
                delay(SEARCH_DEBOUNCE_MS)
                waitFor(now.retryAt)
                try {
                    val owners = customers.search(workspace, text).filter { it.id != now.from.id }
                    patchOwners(token, text) { it.copy(owners = owners, ownersFor = text, searching = false, retryAt = null) }
                } catch (failure: GarageFailure) {
                    patchOwners(token, text) { it.copy(searching = false, notice = failureText(failure), retryAt = retryAtOf(failure)) }
                }
            }
    }

    override fun moveTo(owner: CustomerDto) {
        val now = sheet.value as? CustomerSheet.MoveVehicle ?: return
        if (held(now) || now.searching || now.ownersFor != now.query) return
        // Only an owner listed for the query on screen can receive the vehicle.
        val listed = now.owners.firstOrNull { it.id == owner.id } ?: return
        ownerSearch?.cancel()
        sheet.value = now.copy(busy = true, notice = null)
        launch { token ->
            when (val result = writes.move(now.vehicle, listed)) {
                is WriteResult.Saved -> {
                    finish(token, CustomerResult.VehicleMoved(result.value, now.from, listed))
                }

                is WriteResult.Rejected -> {
                    patch<CustomerSheet.MoveVehicle>(token) { it.copy(busy = false, notice = result.message, retryAt = result.retryAt) }
                }

                WriteResult.Unconfirmed -> {
                    val holder = writes.ownerOf(now.vehicle)
                    if (holder?.id == listed.id) {
                        finish(token, CustomerResult.VehicleMoved(now.vehicle.copy(customerId = listed.id), now.from, listed))
                    } else {
                        patch<CustomerSheet.MoveVehicle>(token) { it.copy(busy = false, notice = UNCONFIRMED) }
                    }
                }
            }
        }
    }

    /** Applies an owner search reply only while its query is still the one on screen. */
    private fun patchOwners(
        token: Long,
        text: String,
        change: (CustomerSheet.MoveVehicle) -> CustomerSheet,
    ) {
        val now = sheet.value
        if (token == opened && now is CustomerSheet.MoveVehicle && now.query == text && !now.busy) sheet.value = change(now)
    }

    private fun held(now: CustomerSheet) = now.busy || coolingDown(now.retryAt)

    private suspend fun create(
        token: Long,
        form: CustomerForm,
    ) {
        when (val result = writes.create(form)) {
            is WriteResult.Saved -> {
                finish(token, CustomerResult.Created(result.value))
            }

            is WriteResult.Rejected -> {
                patch<CustomerSheet.NewCustomer>(token) { it.copy(busy = false, notice = result.message, retryAt = result.retryAt) }
            }

            WriteResult.Unconfirmed -> {
                // Search before anything is sent again; if even that fails, Save searches first next time.
                val found =
                    try {
                        writes.phoneMatches(form.phone).matches
                    } catch (_: GarageFailure) {
                        null
                    }
                patch<CustomerSheet.NewCustomer>(token) { it.copy(busy = false, matches = found, notice = UNCONFIRMED) }
            }
        }
    }

    /** Reloads the customer after an unconfirmed edit. A server copy that already holds the edit confirms it. */
    private suspend fun reconcileEdit(
        token: Long,
        sent: CustomerSheet.EditCustomer,
        change: EmailChange,
    ) {
        val fresh = writes.reload(sent.customer)
        if (fresh != null && CustomerSaves.holds(fresh, sent.form, sent.customer.email, change)) {
            finish(token, CustomerResult.Updated(fresh))
        } else {
            patch<CustomerSheet.EditCustomer>(token) { it.copy(customer = fresh ?: it.customer, busy = false, notice = UNCONFIRMED) }
        }
    }

    private fun open(next: CustomerSheet) {
        opened++
        ownerSearch?.cancel()
        sheet.value = next
    }

    private fun launch(block: suspend (token: Long) -> Unit) {
        val token = opened
        scope.launch { block(token) }
    }

    private inline fun <reified S : CustomerSheet> patch(
        token: Long,
        change: (S) -> CustomerSheet,
    ) {
        val now = sheet.value
        if (token == opened && now is S) sheet.value = change(now)
    }

    /** Closes the sheet and reports [result], or only asks for a reload when the person already closed the sheet. */
    private fun finish(
        token: Long,
        result: CustomerResult,
    ) {
        if (token != opened) {
            onResult(CustomerResult.Changed)
            return
        }
        opened++
        sheet.value = null
        onResult(result)
    }

    private fun CustomerDto.with(vehicle: VehicleDto) = copy(vehicles = vehicles.filter { it.id != vehicle.id } + vehicle)

    companion object {
        const val SEARCH_DEBOUNCE_MS = 300L
    }
}

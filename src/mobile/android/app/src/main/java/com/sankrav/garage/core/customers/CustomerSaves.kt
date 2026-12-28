package com.sankrav.garage.core.customers

import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.EmailChange
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.PlateFormat

/** The reads and writes behind [CustomerEditor], kept apart so the sheet state machine stays small. */
internal class CustomerSaves(
    private val customers: CustomerRepository,
    private val workspace: Workspace,
) {
    /** Customers sharing [phone]'s last ten digits. [complete] is false when the server cap may have hidden some. */
    class PhoneMatches(
        val matches: List<CustomerDto>,
        val complete: Boolean,
    )

    suspend fun phoneMatches(phone: String): PhoneMatches {
        val digits = PhoneFormat.lastTenDigits(phone)
        val results = customers.search(workspace, digits.ifEmpty { phone.trim() })
        return PhoneMatches(results.filter { PhoneFormat.isSameNumber(it.phone, phone) }, results.size < CustomerLimits.RESULTS)
    }

    suspend fun create(form: CustomerForm) =
        attemptWrite { customers.create(workspace, form.name, form.phone, form.email, form.messagesAllowed) }

    suspend fun addVehicle(
        owner: CustomerDto,
        form: VehicleForm,
    ) = attemptWrite {
        customers.createVehicle(workspace, owner.id, PlateFormat.format(form.registration), form.makeModel, form.fuelType.code)
    }

    suspend fun update(
        customer: CustomerDto,
        form: CustomerForm,
        change: EmailChange,
    ) = attemptWrite { customers.update(workspace, customer.id, form.name, form.phone, change, form.messagesAllowed) }

    suspend fun move(
        vehicle: VehicleDto,
        owner: CustomerDto,
    ) = attemptWrite { customers.updateVehicle(workspace, vehicle.id, owner.id, vehicle.registrationNumber, vehicle.makeModel) }

    /** The owner's vehicles whose registration reads like [registration], or none when the reload fails. */
    suspend fun vehiclesLike(
        owner: CustomerDto,
        registration: String,
    ): List<VehicleDto> {
        val key = PlateFormat.searchForm(registration)
        return quietly { customers.search(workspace, key) }
            ?.firstOrNull { it.id == owner.id }
            ?.vehicles
            ?.filter { PlateFormat.searchForm(it.registrationNumber) == key }
            .orEmpty()
    }

    suspend fun reload(customer: CustomerDto): CustomerDto? {
        val query = PhoneFormat.lastTenDigits(customer.phone).ifEmpty { customer.name }
        return quietly { customers.search(workspace, query) }?.firstOrNull { it.id == customer.id }
    }

    suspend fun ownerOf(vehicle: VehicleDto): CustomerDto? =
        quietly { customers.search(workspace, PlateFormat.searchForm(vehicle.registrationNumber)) }
            ?.firstOrNull { owner -> owner.vehicles.any { it.id == vehicle.id } }

    private suspend fun <T> quietly(block: suspend () -> T): T? =
        try {
            block()
        } catch (_: GarageFailure) {
            null
        }

    companion object {
        /** True when the server copy already shows the edit, so it was saved. */
        fun holds(
            fresh: CustomerDto,
            form: CustomerForm,
            before: String?,
            change: EmailChange,
        ): Boolean {
            val email =
                when (change) {
                    EmailChange.Unchanged -> before
                    EmailChange.Clear -> null
                    is EmailChange.Replace -> change.email
                }
            return fresh.name == form.name.trim() &&
                fresh.phone == PhoneFormat.saved(form.phone) &&
                fresh.email == email &&
                fresh.messagesAllowed == form.messagesAllowed
        }
    }
}

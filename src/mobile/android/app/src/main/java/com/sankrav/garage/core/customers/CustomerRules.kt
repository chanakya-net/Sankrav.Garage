package com.sankrav.garage.core.customers

import com.sankrav.garage.R
import com.sankrav.garage.core.api.EmailChange
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.text.PlateFormat
import com.sankrav.garage.core.text.TextValue
import java.util.Locale

/** Server limits for customers, vehicles and their search (Customer.cs, Vehicle.cs, SearchCustomersQuery). */
internal object CustomerLimits {
    const val NAME = 160
    const val PHONE = 32
    const val EMAIL = 254
    const val REGISTRATION = 32
    const val MAKE_MODEL = 120
    const val SEARCH = 100

    /** The server returns at most this many customers; reaching it means the list may be incomplete. */
    const val RESULTS = 20
}

internal data class CustomerForm(
    val name: String = "",
    val phone: String = "",
    val email: String = "",
    /** The switch for WhatsApp messages. It starts on, also for a customer who was never asked. */
    val messagesAllowed: Boolean = true,
)

internal data class CustomerErrors(
    val name: TextValue? = null,
    val phone: TextValue? = null,
    val email: TextValue? = null,
) {
    val any: Boolean
        get() = name != null || phone != null || email != null
}

internal enum class FuelType(
    val code: String,
    val label: Int,
) {
    Petrol("petrol", R.string.vehicle_fuel_petrol),
    Diesel("diesel", R.string.vehicle_fuel_diesel),
    Electric("electric", R.string.vehicle_fuel_electric),
    Hybrid("hybrid", R.string.vehicle_fuel_hybrid),
}

internal data class VehicleForm(
    val registration: String = "",
    val makeModel: String = "",
    val fuelType: FuelType = FuelType.Petrol,
)

internal data class VehicleErrors(
    val registration: TextValue? = null,
    val makeModel: TextValue? = null,
) {
    val any: Boolean
        get() = registration != null || makeModel != null
}

/** Client-side checks that mirror the server, so most mistakes are caught before a request is sent. */
internal object CustomerRules {
    private const val LOCAL_MAX = 64
    private const val DOMAIN_MIN = 3
    private const val DOMAIN_MAX = 253
    private const val LABEL_MAX = 63
    private const val TLD_MIN = 2
    private const val SPACE = 0x20
    private const val DELETE = 0x7F

    fun validate(form: CustomerForm): CustomerErrors {
        val name = form.name.trim()
        val phone = form.phone.trim()
        val email = form.email.trim()
        return CustomerErrors(
            name =
                when {
                    name.isEmpty() -> TextValue.Resource(R.string.error_customer_invalid_name)
                    name.length > CustomerLimits.NAME -> tooLong(CustomerLimits.NAME)
                    else -> null
                },
            phone =
                when {
                    PhoneFormat.digits(phone).isEmpty() -> TextValue.Resource(R.string.error_customer_invalid_phone)
                    phone.length > CustomerLimits.PHONE -> tooLong(CustomerLimits.PHONE)
                    else -> null
                },
            email =
                when {
                    email.isEmpty() -> null
                    email.length > CustomerLimits.EMAIL -> tooLong(CustomerLimits.EMAIL)
                    !isValidEmail(email) -> TextValue.Resource(R.string.error_invalid_email)
                    else -> null
                },
        )
    }

    fun validate(form: VehicleForm): VehicleErrors {
        val registration = PlateFormat.format(form.registration)
        return VehicleErrors(
            registration =
                when {
                    PlateFormat.searchForm(registration).isEmpty() -> TextValue.Resource(R.string.error_vehicle_invalid_registration)
                    registration.length > CustomerLimits.REGISTRATION -> tooLong(CustomerLimits.REGISTRATION)
                    else -> null
                },
            makeModel = if (form.makeModel.trim().length > CustomerLimits.MAKE_MODEL) tooLong(CustomerLimits.MAKE_MODEL) else null,
        )
    }

    /**
     * The email operation for a customer update. An untouched field (same address, or still empty) leaves the stored
     * email alone; a field emptied on purpose clears it; anything else replaces it.
     */
    fun emailChange(
        original: String?,
        typed: String,
    ): EmailChange {
        val value = typed.trim()
        val stored = original?.trim().orEmpty()
        return when {
            value.equals(stored, ignoreCase = true) -> EmailChange.Unchanged
            value.isEmpty() -> EmailChange.Clear
            else -> EmailChange.Replace(value.lowercase(Locale.ROOT))
        }
    }

    /** Mirrors ContactNormalization.IsValidEmail on the server. */
    fun isValidEmail(email: String): Boolean {
        val at = email.indexOf('@')
        val valid =
            email.isNotBlank() &&
                email.length <= CustomerLimits.EMAIL &&
                email.none { it.code <= SPACE || it.code == DELETE } &&
                at in 1..LOCAL_MAX &&
                at == email.lastIndexOf('@')
        if (!valid) return false
        val local = email.substring(0, at)
        if (local.startsWith('.') || local.endsWith('.') || local.contains("..")) return false
        return isValidDomain(email.substring(at + 1))
    }

    private fun isValidDomain(domain: String): Boolean {
        if (domain.length !in DOMAIN_MIN..DOMAIN_MAX || domain.startsWith('.') || domain.endsWith('.') || domain.contains("..")) {
            return false
        }
        val labels = domain.split('.')
        val last = labels.last()
        if (labels.size < 2 || last.length < TLD_MIN || !last.all { it in 'a'..'z' || it in 'A'..'Z' }) return false
        return labels.all { label ->
            label.length in 1..LABEL_MAX &&
                !label.startsWith('-') &&
                !label.endsWith('-') &&
                label.all { it.isAsciiLetterOrDigit() || it == '-' }
        }
    }

    private fun Char.isAsciiLetterOrDigit() = this in 'a'..'z' || this in 'A'..'Z' || this in '0'..'9'

    private fun tooLong(limit: Int) = TextValue.Resource(R.string.validation_too_long, listOf(limit.toString()))
}

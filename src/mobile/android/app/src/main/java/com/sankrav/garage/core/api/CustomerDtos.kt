package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable
internal data class VehicleDto(
    val id: String,
    val customerId: String,
    val registrationNumber: String,
    val makeModel: String? = null,
    val lastOdometerKm: Int? = null,
    val fuelType: String? = null,
)

@Serializable
internal data class CustomerDto(
    val id: String,
    val name: String,
    val phone: String,
    val email: String? = null,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    val vehicles: List<VehicleDto> = emptyList(),
    /** Whether the customer agrees to WhatsApp messages. Null means nobody has asked yet. */
    val messagesAllowed: Boolean? = null,
)

@Serializable
internal class CustomerRequest(
    val name: String,
    val phone: String,
    val messagesAllowed: Boolean,
    val email: String? = null,
)

@Serializable
internal class VehicleRequest(
    val customerId: String,
    val registrationNumber: String,
    val makeModel: String? = null,
    val fuelType: String? = null,
)

/** The three distinct email operations on a customer update. */
internal sealed interface EmailChange {
    /** Omits the property; the server keeps the stored email. */
    data object Unchanged : EmailChange

    /** Sends an explicit JSON null; the server clears the email. */
    data object Clear : EmailChange

    data class Replace(
        val email: String,
    ) : EmailChange
}

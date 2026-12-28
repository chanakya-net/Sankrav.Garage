package com.sankrav.garage.core.api

import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

internal class CustomerRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) {
    /** Searches by name, phone or plate. An empty query is omitted. The server returns at most 20 customers. */
    suspend fun search(
        workspace: Workspace,
        query: String,
    ): List<CustomerDto> =
        session.read(workspace.epoch) { token ->
            api.get<List<CustomerDto>>("customers", token, searchQuery(query))
        }

    suspend fun get(
        workspace: Workspace,
        customerId: String,
    ): CustomerDto =
        session.read(workspace.epoch) { token ->
            val customer = api.get<CustomerDto>("customers/$customerId", token)
            if (customer.id != customerId) throw ProtocolFailure()
            customer
        }

    suspend fun create(
        workspace: Workspace,
        name: String,
        phone: String,
        email: String?,
        messagesAllowed: Boolean,
    ): CustomerDto {
        val body = jsonOf(CustomerRequest(name.trim(), phone.trim(), messagesAllowed, email?.trim()?.takeIf { it.isNotEmpty() }))
        return session.write(workspace.epoch) { token -> api.send<CustomerDto>(Verb.Post, "customers", token, body).value }
    }

    suspend fun update(
        workspace: Workspace,
        customerId: String,
        name: String,
        phone: String,
        email: EmailChange,
        messagesAllowed: Boolean,
    ): CustomerDto {
        val body = updateBody(name, phone, email, messagesAllowed)
        return session.write(workspace.epoch) { token ->
            api.send<CustomerDto>(Verb.Patch, "customers/$customerId", token, body).value
        }
    }

    suspend fun createVehicle(
        workspace: Workspace,
        customerId: String,
        registrationNumber: String,
        makeModel: String?,
        fuelType: String? = null,
    ): VehicleDto {
        val model = makeModel?.trim()?.takeIf { it.isNotEmpty() }
        val body = jsonOf(VehicleRequest(customerId, registrationNumber.trim(), model, fuelType))
        return session.write(workspace.epoch) { token -> api.send<VehicleDto>(Verb.Post, "vehicles", token, body).value }
    }

    /** Edits a vehicle. A different [customerId] moves it; earlier jobs keep their original customer. */
    suspend fun updateVehicle(
        workspace: Workspace,
        vehicleId: String,
        customerId: String,
        registrationNumber: String,
        makeModel: String?,
    ): VehicleDto {
        val body = jsonOf(VehicleRequest(customerId, registrationNumber.trim(), makeModel?.trim()?.takeIf { it.isNotEmpty() }))
        return session.write(workspace.epoch) { token ->
            api.send<VehicleDto>(Verb.Patch, "vehicles/$vehicleId", token, body).value
        }
    }

    companion object {
        fun searchQuery(query: String): Map<String, String> =
            query.trim().takeIf { it.isNotEmpty() }?.let { mapOf("search" to it) } ?: emptyMap()

        /** Builds the PATCH body so the three email operations stay distinct on the wire. */
        fun updateBody(
            name: String,
            phone: String,
            email: EmailChange,
            messagesAllowed: Boolean,
        ): JsonObject {
            val fields =
                linkedMapOf(
                    "name" to JsonPrimitive(name.trim()),
                    "phone" to JsonPrimitive(phone.trim()),
                    "messagesAllowed" to JsonPrimitive(messagesAllowed),
                )
            when (email) {
                EmailChange.Unchanged -> Unit
                EmailChange.Clear -> fields["email"] = JsonNull
                is EmailChange.Replace -> fields["email"] = JsonPrimitive(email.email.trim())
            }
            return JsonObject(fields)
        }
    }
}

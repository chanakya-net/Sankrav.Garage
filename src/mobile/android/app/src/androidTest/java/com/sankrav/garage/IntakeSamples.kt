package com.sankrav.garage

import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerSheetHandler
import com.sankrav.garage.core.customers.VehicleForm
import com.sankrav.garage.core.db.IntakeDraft
import com.sankrav.garage.core.db.MemberScope
import com.sankrav.garage.features.intake.CustomerSearch
import com.sankrav.garage.features.intake.IntakeActions
import com.sankrav.garage.features.intake.IntakeForm
import com.sankrav.garage.features.intake.IntakeState
import com.sankrav.garage.features.intake.IntakeStep
import com.sankrav.garage.features.intake.IntakeText
import com.sankrav.garage.features.intake.SubmitState
import java.time.Instant
import java.time.LocalDate

/** Two customers who share a phone, and intake states built from them. */
internal object IntakeSamples {
    private val created = Instant.parse("2026-12-01T10:00:00Z")
    val ravi =
        CustomerDto(
            "c1",
            "Ravi Kumar",
            "+91 98450 00000",
            "ravi@example.test",
            created,
            listOf(VehicleDto("v1", "c1", "KA01AB1234", "Maruti Swift", 42_000)),
        )
    val meena =
        CustomerDto(
            "c2",
            "Meena",
            "9845000000",
            null,
            created,
            listOf(VehicleDto("v2", "c2", "KA02CD5678", "Honda Activa"), VehicleDto("v3", "c2", "MH12XY0007", "Tata Nexon")),
        )

    fun picking() = IntakeState(loading = false, search = CustomerSearch("98450", listOf(ravi.copy(name = "Ravi"), meena), searched = true))

    fun details(submit: SubmitState) =
        picking().copy(
            step = IntakeStep.Details,
            draft =
                IntakeDraft(
                    MemberScope("u1", "w1", "m1"),
                    "k1",
                    "c1",
                    "Ravi",
                    "+91 98450 00000",
                    "v1",
                    "KA01AB1234",
                    "Maruti Swift",
                    42_000,
                ),
            form =
                IntakeForm(
                    odometer = "41500",
                    fuel = 3,
                    complaint = "Brakes squeal at low speed",
                    requestedWork = "General service",
                    handover = LocalDate.of(2026, 12, 20),
                ),
            submit = submit,
        )
}

internal class RecordingIntakeActions : IntakeActions {
    val calls = mutableListOf<String>()

    override fun search(query: String) {
        calls += "search:$query"
    }

    override fun retrySearch() {
        calls += "retrySearch"
    }

    override fun newCustomer() {
        calls += "newCustomer"
    }

    override fun addVehicle(customer: CustomerDto) {
        calls += "addVehicle:" + customer.id
    }

    override fun editCustomer(customer: CustomerDto) {
        calls += "editCustomer:" + customer.id
    }

    override fun pick(
        customer: CustomerDto,
        vehicle: VehicleDto,
    ) {
        calls += "pick:" + customer.id + ":" + vehicle.id
    }

    override fun startOver() {
        calls += "startOver"
    }

    override fun change() {
        calls += "change"
    }

    override fun setOdometer(text: String) {
        calls += "odometer:$text"
    }

    override fun setFuel(level: Int?) {
        calls += "fuel:$level"
    }

    override fun setText(
        field: IntakeText,
        value: String,
    ) {
        calls += "text:" + field.name
    }

    override fun setHandover(date: LocalDate?) {
        calls += "handover:$date"
    }

    override fun next() {
        calls += "next"
    }

    override fun setEstimate(value: String) {
        calls += "estimate:" + value
    }

    override fun submit() {
        calls += "submit"
    }

    override fun reviewReusedKey() {
        calls += "reviewReusedKey"
    }
}

internal class RecordingSheetHandler : CustomerSheetHandler {
    var lastVehicle: VehicleForm? = null
    val calls = mutableListOf<String>()

    override fun dismiss() {
        calls += "dismiss"
    }

    override fun changeCustomer(form: CustomerForm) {
        calls += "changeCustomer"
    }

    override fun changeVehicle(form: VehicleForm) {
        lastVehicle = form
        calls += "changeVehicle"
    }

    override fun saveCustomer() {
        calls += "saveCustomer"
    }

    override fun createAnyway() {
        calls += "createAnyway"
    }

    override fun useCustomer(customer: CustomerDto) {
        calls += "useCustomer:" + customer.id
    }

    override fun saveVehicle() {
        calls += "saveVehicle"
    }

    override fun useVehicle(vehicle: VehicleDto) {
        calls += "useVehicle:" + vehicle.id
    }

    override fun saveEdit() {
        calls += "saveEdit"
    }

    override fun moveVehicle(
        vehicle: VehicleDto,
        from: CustomerDto,
    ) {
        calls += "moveVehicle:" + vehicle.id
    }

    override fun searchOwners(query: String) {
        calls += "searchOwners"
    }

    override fun moveTo(owner: CustomerDto) {
        calls += "moveTo:" + owner.id
    }
}

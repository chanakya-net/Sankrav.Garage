package com.sankrav.garage

import com.sankrav.garage.core.api.EmailChange
import com.sankrav.garage.core.customers.CustomerForm
import com.sankrav.garage.core.customers.CustomerRules
import com.sankrav.garage.core.customers.VehicleForm
import com.sankrav.garage.core.customers.registrationInput
import com.sankrav.garage.core.text.TextValue
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal class CustomerRulesTest {
    @Test
    fun emailFieldMapsToTheThreeWireOperations() {
        assertEquals(EmailChange.Unchanged, CustomerRules.emailChange("ravi@example.test", " RAVI@example.test "))
        assertEquals(EmailChange.Unchanged, CustomerRules.emailChange(null, "  "))
        assertEquals(EmailChange.Clear, CustomerRules.emailChange("ravi@example.test", ""))
        assertEquals(EmailChange.Replace("ravi.k@example.test"), CustomerRules.emailChange(null, " Ravi.K@Example.test"))
    }

    @Test
    fun emailCheckMirrorsTheServer() {
        assertTrue(CustomerRules.isValidEmail("ravi.k@mail.example.in"))
        assertFalse(CustomerRules.isValidEmail("ravi@example"))
        assertFalse(CustomerRules.isValidEmail("ravi..k@example.in"))
        assertFalse(CustomerRules.isValidEmail("ravi@-example.in"))
        assertFalse(CustomerRules.isValidEmail("ravi k@example.in"))
        assertFalse(CustomerRules.isValidEmail("a@b@example.in"))
        assertFalse(CustomerRules.isValidEmail("ravi@example.i1"))
    }

    @Test
    fun customerLimitsFollowTheServer() {
        val ok = CustomerRules.validate(CustomerForm(" Ravi ", "+91 98450 00000"))
        assertFalse(ok.any)
        val long = CustomerRules.validate(CustomerForm("n".repeat(161), "9".repeat(33), "a".repeat(250) + "@x.in"))
        assertEquals(TextValue.Resource(R.string.validation_too_long, listOf("160")), long.name)
        assertEquals(TextValue.Resource(R.string.validation_too_long, listOf("32")), long.phone)
        assertEquals(TextValue.Resource(R.string.validation_too_long, listOf("254")), long.email)
        assertEquals(
            TextValue.Resource(R.string.error_customer_invalid_phone),
            CustomerRules.validate(CustomerForm("Ravi", "call me")).phone,
        )
    }

    @Test
    fun vehicleLimitsFollowTheServer() {
        assertFalse(CustomerRules.validate(VehicleForm("ka 01  ab 1234", "Maruti Swift")).any)
        assertEquals(
            TextValue.Resource(R.string.error_vehicle_invalid_registration),
            CustomerRules.validate(VehicleForm(" -- ")).registration,
        )
        assertEquals(
            TextValue.Resource(R.string.validation_too_long, listOf("32")),
            CustomerRules.validate(VehicleForm("A".repeat(33))).registration,
        )
        assertEquals(
            TextValue.Resource(R.string.validation_too_long, listOf("120")),
            CustomerRules.validate(VehicleForm("KA01", "m".repeat(121))).makeModel,
        )
        assertNull(CustomerRules.validate(VehicleForm("KA01", "m".repeat(120))).makeModel)
    }

    @Test
    fun registrationIsTypedInCapitals() {
        assertEquals("KA 01 AB 1234", registrationInput("ka 01 ab 1234"))
    }
}

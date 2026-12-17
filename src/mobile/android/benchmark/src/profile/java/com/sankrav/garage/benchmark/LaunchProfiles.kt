package com.sankrav.garage.benchmark

import androidx.benchmark.macro.junit4.BaselineProfileRule
import org.junit.Rule
import org.junit.Test

internal class LaunchProfiles {
    @get:Rule
    val profile = BaselineProfileRule()

    @Test
    fun startup() {
        profile.collect(
            packageName = TARGET,
            includeInStartupProfile = true,
            filterPredicate = ::appRule,
        ) {
            pressHome()
            openGarage()
        }
    }

    @Test
    fun preferences() {
        profile.collect(
            packageName = TARGET,
            filterPredicate = ::appRule,
        ) {
            pressHome()
            openGarage()
            openPreferences()
        }
    }

    // Dependencies ship their own rules. Only merge methods from our unminified app.
    private fun appRule(rule: String) = rule.contains("Lcom/sankrav/garage/")

    private companion object {
        const val TARGET = "com.sankrav.garage.dev.profile"
    }
}

package com.sankrav.garage.benchmark

import androidx.benchmark.macro.MacrobenchmarkScope
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until

private const val READY_MS = 10_000L

/** Cold start ends on Sign In once the root has restored (no remembered session on a benchmark device). */
internal fun MacrobenchmarkScope.openGarage() {
    startActivityAndWait()
    val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    check(device.wait(Until.hasObject(By.res("sign-in").enabled(true)), READY_MS)) {
        "Sign in was not ready"
    }
}

/** Preferences are reachable from Sign In before anyone signs in (screen 17). */
internal fun openPreferences() {
    val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
    val button = checkNotNull(device.findObject(By.res("preferences")))
    button.click()
    check(device.wait(Until.hasObject(By.res("settings-Language")), READY_MS)) {
        "Settings screen did not open"
    }
}

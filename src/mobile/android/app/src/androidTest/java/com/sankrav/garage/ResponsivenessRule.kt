package com.sankrav.garage

import android.os.StrictMode
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertTrue
import org.junit.rules.ExternalResource

internal class ResponsivenessRule : ExternalResource() {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private lateinit var previous: StrictMode.ThreadPolicy
    private val violations = mutableListOf<String>()

    override fun before() {
        instrumentation.runOnMainSync {
            previous = StrictMode.getThreadPolicy()
            StrictMode.setThreadPolicy(responsivenessPolicy { violations.add(it) })
        }
    }

    override fun after() {
        try {
            instrumentation.waitForIdleSync()
        } finally {
            instrumentation.runOnMainSync { StrictMode.setThreadPolicy(previous) }
        }
        assertTrue("Application I/O on the main thread: $violations", violations.isEmpty())
    }
}

// The platform can load resources internally. Attribute a violation only when our code
// called the blocking API directly, and expose the category without paths or values.
internal fun responsivenessPolicy(report: (String) -> Unit): StrictMode.ThreadPolicy =
    StrictMode.ThreadPolicy
        .Builder()
        .detectDiskReads()
        .detectDiskWrites()
        .detectNetwork()
        .penaltyListener({ it.run() }) { violation ->
            val caller =
                violation.stackTrace.firstOrNull { frame ->
                    !frame.className.startsWith("android.os.StrictMode") &&
                        !frame.className.startsWith("android.os.strictmode.") &&
                        !(frame.className.startsWith("android.app.") && frame.className.endsWith("Os")) &&
                        !frame.className.startsWith("java.") &&
                        !frame.className.startsWith("libcore.") &&
                        !frame.className.startsWith("kotlin.io.")
                }
            if (caller?.className?.startsWith("com.sankrav.garage.") == true) {
                report(violation.javaClass.simpleName)
            }
        }.build()

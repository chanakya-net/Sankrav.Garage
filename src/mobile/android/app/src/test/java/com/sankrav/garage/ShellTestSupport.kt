package com.sankrav.garage

/** Waits up to [timeoutMs] of real time for work on OkHttp threads to reach [condition]. */
internal fun pollUntil(
    timeoutMs: Long = 5_000,
    condition: () -> Boolean,
) {
    val deadline = System.currentTimeMillis() + timeoutMs
    while (!condition()) {
        check(System.currentTimeMillis() < deadline) { "Condition not reached in time" }
        Thread.sleep(POLL_MS)
    }
}

private const val POLL_MS = 10L

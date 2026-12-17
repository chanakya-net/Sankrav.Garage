package com.sankrav.garage.core.db

import android.database.SQLException
import com.sankrav.garage.core.storage.StorageFailure

/** Runs Room work, turning database errors such as a full disk into the typed [StorageFailure]. */
internal suspend fun <T> stored(block: suspend () -> T): T =
    try {
        block()
    } catch (_: SQLException) {
        throw StorageFailure()
    }

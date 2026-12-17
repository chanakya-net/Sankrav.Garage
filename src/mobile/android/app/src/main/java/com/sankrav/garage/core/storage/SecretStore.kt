package com.sankrav.garage.core.storage

import com.sankrav.garage.core.api.GarageFailure

internal interface SecretStore {
    suspend fun read(name: String): String?

    suspend fun write(
        name: String,
        value: String,
    )
}

/** Secure storage or the local database failed. Part of the one failure family callers handle. */
internal class StorageFailure : GarageFailure("Secure storage operation failed")

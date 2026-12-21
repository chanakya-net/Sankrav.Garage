package com.sankrav.garage.core.auth

import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.storage.SecretStore
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import java.time.Instant

/**
 * The durable side of a remembered session in [SecretStore]. One key holds either the current refresh token or a
 * pending-rotation marker, replaced atomically. A second key holds the logout-incomplete marker (an account ID,
 * never a credential). Memory-only sessions never write the credential key.
 */
internal class RememberedSession(
    private val store: SecretStore,
) {
    sealed interface Stored {
        data object None : Stored

        /** A rotation was in flight or the record is unreadable. The token may be consumed. */
        data object Pending : Stored

        class Ready(
            val refreshToken: String,
            val refreshExpiresAt: Instant,
            val userId: String,
            val sessionId: String,
            val workshopId: String?,
        ) : Stored {
            override fun toString() = "Ready"
        }
    }

    @Serializable
    private class Record(
        val pending: Boolean = false,
        val refreshToken: String? = null,
        val refreshExpiresAt: Long? = null,
        val userId: String? = null,
        val sessionId: String? = null,
        val workshopId: String? = null,
    )

    suspend fun read(): Stored {
        val raw =
            try {
                store.read(CREDENTIAL)
            } catch (_: StorageFailure) {
                return Stored.Pending
            } ?: return Stored.None
        val record =
            try {
                garageJson.decodeFromString<Record>(raw)
            } catch (_: SerializationException) {
                return Stored.Pending
            }
        val token = record.refreshToken
        val expires = record.refreshExpiresAt
        val user = record.userId
        val session = record.sessionId
        if (record.pending || token == null || expires == null || user == null || session == null) return Stored.Pending
        return Stored.Ready(token, Instant.ofEpochMilli(expires), user, session, record.workshopId)
    }

    /** Replaces the token with a marker before a one-use token is presented. Throws [StorageFailure]. */
    suspend fun markPending() = store.write(CREDENTIAL, garageJson.encodeToString(Record.serializer(), Record(pending = true)))

    /** Commits a validated token. Throws [StorageFailure]. */
    suspend fun commit(credentials: Credentials) =
        save(
            Stored.Ready(
                credentials.refresh,
                credentials.refreshExpiresAt,
                credentials.user.id,
                credentials.sessionId,
                credentials.active?.workshopId,
            ),
        )

    suspend fun save(ready: Stored.Ready) {
        val record =
            Record(
                refreshToken = ready.refreshToken,
                refreshExpiresAt = ready.refreshExpiresAt.toEpochMilli(),
                userId = ready.userId,
                sessionId = ready.sessionId,
                workshopId = ready.workshopId,
            )
        store.write(CREDENTIAL, garageJson.encodeToString(Record.serializer(), record))
    }

    /** Deletes the credential or marker. Throws [StorageFailure] when the file survives. */
    suspend fun clear() = store.write(CREDENTIAL, "")

    suspend fun shared(): Boolean =
        try {
            store.read(AuthRepository.SHARED) == "true"
        } catch (_: StorageFailure) {
            true
        }

    suspend fun logoutIncomplete(): String? =
        try {
            store.read(LOGOUT)?.takeIf { it.isNotBlank() }
        } catch (_: StorageFailure) {
            UNKNOWN_ACCOUNT
        }

    suspend fun markLogout(userId: String) = store.write(LOGOUT, userId)

    suspend fun clearLogout() = store.write(LOGOUT, "")

    companion object {
        const val CREDENTIAL = "garage-session"
        const val LOGOUT = "garage-logout"

        /** An unreadable logout marker still blocks unlock; cleanup then covers every account. */
        const val UNKNOWN_ACCOUNT = "*"
    }
}

package com.sankrav.garage.core.db

import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.storage.StorageFailure
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException

/**
 * What staff need to recognise a frozen command after sign-out deleted its draft: the vehicle and who brought it.
 * Kept only inside the sealed payload, never in plain columns, and never sent.
 */
@Serializable
internal data class OperationSummary(
    val registrationNumber: String? = null,
    val makeModel: String? = null,
    val customerName: String? = null,
    val customerPhone: String? = null,
) {
    override fun toString() = "OperationSummary"
}

/**
 * The plaintext inside a sealed journal payload. Records written before summaries existed hold the bare body; newer
 * ones hold a marked envelope with the exact body text, so the submitted bytes never change.
 */
internal object JournalPayload {
    private const val MARKER = "garage-journal-v2\n"

    @Serializable
    private class Envelope(
        val body: String,
        val summary: OperationSummary? = null,
    )

    fun encode(
        body: String,
        summary: OperationSummary?,
    ): String = MARKER + garageJson.encodeToString(Envelope.serializer(), Envelope(body, summary))

    /** The exact body and its summary (null for earlier records). Throws [StorageFailure] for a damaged envelope. */
    fun decode(plain: String): Pair<String, OperationSummary?> {
        if (!plain.startsWith(MARKER)) return plain to null
        val envelope =
            try {
                garageJson.decodeFromString(Envelope.serializer(), plain.removePrefix(MARKER))
            } catch (_: SerializationException) {
                throw StorageFailure()
            } catch (_: IllegalArgumentException) {
                throw StorageFailure()
            }
        return envelope.body to envelope.summary
    }
}

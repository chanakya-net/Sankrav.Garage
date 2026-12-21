package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.decodeFromJsonElement
import okhttp3.ResponseBody
import retrofit2.Response
import java.io.IOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.UnknownHostException
import java.time.Clock
import java.time.Instant
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException

internal open class GarageFailure(
    message: String,
    cause: Throwable? = null,
) : Exception(message, cause)

/**
 * A definitive HTTP error from the Garage API. Only safe, typed parts of the PublicError envelope are kept:
 * the dotted [code], field [fieldCodes], an optional [current] record for revision conflicts, blocking [lineIds]
 * and the earliest permitted retry ([retryAt]). Server titles and descriptions are never retained.
 */
internal class ApiFailure(
    val status: Int,
    val code: String? = null,
    val fieldCodes: List<String> = emptyList(),
    val current: JsonElement? = null,
    val lineIds: List<String> = emptyList(),
    val retryAt: Instant? = null,
) : GarageFailure("Garage request failed") {
    val identityUnavailable: Boolean get() = status == 503 && code == "Identity.Unavailable"

    /** Decodes [current] when present. Callers reload instead when this returns null. */
    inline fun <reified T> currentAs(): T? =
        current?.let {
            try {
                garageJson.decodeFromJsonElement<T>(it)
            } catch (_: SerializationException) {
                null
            } catch (_: IllegalArgumentException) {
                null
            }
        }
}

/** A success with an unexpected status or malformed body. For commands the outcome is uncertain. */
internal class ProtocolFailure : GarageFailure("Invalid garage response")

/**
 * The exchange failed in transport. [mayHaveReachedServer] is false only when no connection was made, so a
 * one-use credential or command was certainly not received.
 */
internal class NetworkFailure(
    cause: IOException,
) : GarageFailure("Garage unreachable", cause) {
    val mayHaveReachedServer: Boolean =
        cause !is UnknownHostException && cause !is ConnectException && cause !is NoRouteToHostException
}

@Serializable
private class PublicFieldErrorDto(
    val code: String? = null,
)

@Serializable
private class PublicErrorDto(
    val code: String? = null,
    val errors: List<PublicFieldErrorDto> = emptyList(),
    val current: JsonElement? = null,
    val lineIds: List<String> = emptyList(),
)

private val SAFE_CODE = Regex("[A-Za-z][A-Za-z0-9_]{0,63}(?:\\.[A-Za-z0-9_]{1,64}){0,4}")
private val SAFE_ID = Regex("[0-9a-fA-F-]{36}")
private const val MAX_RETRY_SECONDS = 86_400L

internal fun problem(
    response: Response<ResponseBody>,
    clock: Clock,
): ApiFailure {
    val retryAt = response.headers()["Retry-After"]?.let { retryAfter(it, clock) }
    val envelope =
        try {
            response.errorBody()?.use { it.string() }?.let { garageJson.decodeFromString<PublicErrorDto>(it) }
        } catch (_: SerializationException) {
            null
        } catch (_: IllegalArgumentException) {
            null
        } catch (_: IOException) {
            null
        }
    return ApiFailure(
        status = response.code(),
        code = envelope?.code?.takeIf { it.matches(SAFE_CODE) || it == "second-factor-needed" },
        fieldCodes = envelope?.errors.orEmpty().mapNotNull { error -> error.code?.takeIf { it.matches(SAFE_CODE) } },
        current = envelope?.current?.takeUnless { it is JsonNull },
        lineIds = envelope?.lineIds.orEmpty().filter { it.matches(SAFE_ID) },
        retryAt = retryAt,
    )
}

/** Parses Retry-After as delta seconds or an HTTP date. Unparseable or absurd values are ignored. */
internal fun retryAfter(
    header: String,
    clock: Clock,
): Instant? {
    val value = header.trim()
    value.toLongOrNull()?.let { seconds ->
        return if (seconds in 0..MAX_RETRY_SECONDS) clock.instant().plusSeconds(seconds) else null
    }
    val now = clock.instant()
    return try {
        ZonedDateTime
            .parse(value, DateTimeFormatter.RFC_1123_DATE_TIME)
            .toInstant()
            .takeIf { it.isAfter(now) && !it.isAfter(now.plusSeconds(MAX_RETRY_SECONDS)) }
    } catch (_: DateTimeParseException) {
        null
    }
}

package com.sankrav.garage.core.api

import kotlinx.serialization.KSerializer
import kotlinx.serialization.SerializationException
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.PrimitiveSerialDescriptor
import kotlinx.serialization.descriptors.SerialDescriptor
import kotlinx.serialization.encoding.Decoder
import kotlinx.serialization.encoding.Encoder
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.encodeToJsonElement
import java.time.Instant
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.format.DateTimeParseException

internal val garageJson =
    Json {
        ignoreUnknownKeys = true
        explicitNulls = false
        encodeDefaults = true
    }

internal inline fun <reified T> jsonOf(value: T): JsonElement = garageJson.encodeToJsonElement(value)

/**
 * Reads server enum names, mapping names this build does not know to [fallback] so a newer API cannot break
 * older screens. The fallback is never written back to the server.
 */
internal open class TolerantEnumSerializer<E : Enum<E>>(
    name: String,
    private val values: List<E>,
    private val fallback: E,
) : KSerializer<E> {
    override val descriptor: SerialDescriptor = PrimitiveSerialDescriptor(name, PrimitiveKind.STRING)

    override fun deserialize(decoder: Decoder): E {
        val raw = decoder.decodeString()
        return values.firstOrNull { it.name == raw } ?: fallback
    }

    override fun serialize(
        encoder: Encoder,
        value: E,
    ) {
        if (value == fallback) throw SerializationException("Unknown value cannot be sent")
        encoder.encodeString(value.name)
    }
}

/** .NET DateTimeOffset values (ISO-8601 with offset, up to seven fractional digits). */
internal object InstantSerializer : KSerializer<Instant> {
    override val descriptor: SerialDescriptor = PrimitiveSerialDescriptor("GarageInstant", PrimitiveKind.STRING)

    override fun deserialize(decoder: Decoder): Instant =
        try {
            OffsetDateTime.parse(decoder.decodeString()).toInstant()
        } catch (error: DateTimeParseException) {
            throw SerializationException("Invalid timestamp", error)
        }

    override fun serialize(
        encoder: Encoder,
        value: Instant,
    ) {
        encoder.encodeString(value.toString())
    }
}

/** .NET DateOnly values (yyyy-MM-dd). */
internal object LocalDateSerializer : KSerializer<LocalDate> {
    override val descriptor: SerialDescriptor = PrimitiveSerialDescriptor("GarageDate", PrimitiveKind.STRING)

    override fun deserialize(decoder: Decoder): LocalDate =
        try {
            LocalDate.parse(decoder.decodeString())
        } catch (error: DateTimeParseException) {
            throw SerializationException("Invalid date", error)
        }

    override fun serialize(
        encoder: Encoder,
        value: LocalDate,
    ) {
        encoder.encodeString(value.toString())
    }
}

package com.sankrav.garage.core.text

import java.time.Instant
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException
import java.time.format.DecimalStyle
import java.util.Locale

/**
 * Dates and instants in the workshop's own time zone (never the phone's), in the active language. Digits are ASCII,
 * like every other number in the app. Unparseable input is returned as received so nothing is silently dropped.
 */
internal object WorkshopDates {
    private const val DATE_PATTERN = "d MMM yyyy"
    private const val STAMP_PATTERN = "d MMM yyyy, HH:mm z"
    private const val SHORT_PATTERN = "d MMM, HH:mm"
    private const val PLAIN_STAMP_PATTERN = "d MMM yyyy, HH:mm"
    private const val DATE_LENGTH = 10
    private val utc: ZoneId = ZoneId.of("UTC")

    /** The workshop zone, or UTC when the identifier is missing or unknown. */
    fun zone(timeZone: String?): ZoneId = runCatching { ZoneId.of(timeZone?.trim().orEmpty()) }.getOrDefault(utc)

    /** Today's calendar date in the workshop zone. */
    fun today(
        timeZone: String?,
        now: Instant,
    ): LocalDate = now.atZone(zone(timeZone)).toLocalDate()

    fun formatDate(
        date: LocalDate,
        locale: Locale,
    ): String = formatter(DATE_PATTERN, locale).format(date)

    /** A calendar date (yyyy-MM-dd) has no zone, so it never shifts a day. */
    fun formatCalendarDate(
        raw: String?,
        locale: Locale,
    ): String {
        val date = parseDate(raw)
        return when {
            raw.isNullOrBlank() -> ""
            date == null -> raw
            else -> formatDate(date, locale)
        }
    }

    /** Day, month, year and 24-hour time with the zone name, as the web shows it. */
    fun formatInstant(
        raw: String?,
        timeZone: String?,
        locale: Locale,
    ): String = formatZoned(raw, timeZone, locale, STAMP_PATTERN)

    /** Day, month, year and 24-hour time in the workshop zone, for lists that name the zone once. */
    fun formatStamp(
        raw: String?,
        timeZone: String?,
        locale: Locale,
    ): String = formatZoned(raw, timeZone, locale, PLAIN_STAMP_PATTERN)

    fun historyDay(
        raw: String,
        timeZone: String?,
        locale: Locale,
    ): String = formatZoned(raw, timeZone, locale, DATE_PATTERN)

    fun historyTime(
        raw: String,
        timeZone: String?,
        locale: Locale,
    ): String = formatZoned(raw, timeZone, locale, "HH:mm")

    /** A short stamp for lists: day, month and time without the year or zone name. */
    fun formatShort(
        raw: String?,
        timeZone: String?,
        locale: Locale,
    ): String = formatZoned(raw, timeZone, locale, SHORT_PATTERN)

    /** The handover date has passed and the vehicle is still being worked on. */
    fun isHandoverOverdue(
        expectedHandover: String?,
        status: JobStatus,
        timeZone: String?,
        now: Instant,
    ): Boolean = (handoverDays(parseDate(expectedHandover), status, timeZone, now) ?: 0L) < 0L

    /** Signed calendar days remaining in the workshop zone. Finished work has no countdown. */
    fun handoverDays(
        due: LocalDate?,
        status: JobStatus?,
        timeZone: String?,
        now: Instant,
    ): Long? {
        if (due == null || status == null || status.isClosed || status == JobStatus.WorkComplete) return null
        return due.toEpochDay() - today(timeZone, now).toEpochDay()
    }

    fun parseDate(raw: String?): LocalDate? =
        try {
            raw
                ?.trim()
                ?.takeIf { it.length >= DATE_LENGTH }
                ?.take(DATE_LENGTH)
                ?.let(LocalDate::parse)
        } catch (_: DateTimeParseException) {
            null
        }

    private fun formatZoned(
        raw: String?,
        timeZone: String?,
        locale: Locale,
        pattern: String,
    ): String {
        val instant = parseInstant(raw)
        return when {
            raw.isNullOrBlank() -> ""
            instant == null -> raw
            else -> formatter(pattern, locale).withZone(zone(timeZone)).format(instant)
        }
    }

    private fun parseInstant(raw: String?): Instant? =
        try {
            raw?.trim()?.let { OffsetDateTime.parse(it).toInstant() }
        } catch (_: DateTimeParseException) {
            null
        }

    private fun formatter(
        pattern: String,
        locale: Locale,
    ): DateTimeFormatter = DateTimeFormatter.ofPattern(pattern, locale).withDecimalStyle(DecimalStyle.STANDARD)
}

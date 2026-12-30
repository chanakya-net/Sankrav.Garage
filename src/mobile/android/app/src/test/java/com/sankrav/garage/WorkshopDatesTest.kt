package com.sankrav.garage

import com.sankrav.garage.core.text.JobStatus
import com.sankrav.garage.core.text.WorkshopDates
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import java.time.LocalDate
import java.util.Locale

internal class WorkshopDatesTest {
    private val english = Locale.forLanguageTag("en-IN")
    private val instant = "2026-12-17T20:45:00Z"

    @Test
    fun instantsUseTheWorkshopZoneNotThePhone() {
        assertEquals("18 Dec 2026, 02:15 IST", WorkshopDates.formatInstant(instant, "Asia/Kolkata", english))
        assertEquals("17 Dec 2026, 20:45 UTC", WorkshopDates.formatInstant(instant, "UTC", english))
        assertEquals("17 Dec 2026, 20:45 UTC", WorkshopDates.formatInstant(instant, null, english))
        assertEquals("17 Dec 2026, 20:45 UTC", WorkshopDates.formatInstant(instant, "Not/AZone", english))
        assertEquals("18 Dec, 02:15", WorkshopDates.formatShort(instant, "Asia/Kolkata", english))
        assertEquals("18 Dec 2026, 02:15", WorkshopDates.formatStamp(instant, "Asia/Kolkata", english))
        assertEquals("18 Dec 2026", WorkshopDates.historyDay(instant, "Asia/Kolkata", english))
        assertEquals("02:15", WorkshopDates.historyTime(instant, "Asia/Kolkata", english))
    }

    @Test
    fun unparseableOrMissingInstantsAreNotInvented() {
        assertEquals("", WorkshopDates.formatInstant(null, "UTC", english))
        assertEquals("", WorkshopDates.formatInstant("  ", "UTC", english))
        assertEquals("yesterday", WorkshopDates.formatInstant("yesterday", "UTC", english))
    }

    @Test
    fun calendarDatesNeverShiftADay() {
        assertEquals("17 Dec 2026", WorkshopDates.formatCalendarDate("2026-12-17", english))
        assertEquals("1 Jan 2027", WorkshopDates.formatCalendarDate("2027-01-01", english))
        assertEquals("", WorkshopDates.formatCalendarDate(null, english))
        assertEquals("soon", WorkshopDates.formatCalendarDate("soon", english))
        assertEquals("17 Dec 2026", WorkshopDates.formatDate(LocalDate.of(2026, 12, 17), english))
    }

    @Test
    fun monthNamesFollowTheLanguageWithAsciiDigits() {
        val hindi = WorkshopDates.formatCalendarDate("2026-12-17", Locale.forLanguageTag("hi-IN"))
        val tamil = WorkshopDates.formatCalendarDate("2026-12-17", Locale.forLanguageTag("ta-IN"))
        assertTrue(hindi, hindi.startsWith("17 ") && hindi.endsWith(" 2026") && hindi != "17 Dec 2026")
        assertTrue(tamil, tamil.startsWith("17 ") && tamil.endsWith(" 2026") && tamil != "17 Dec 2026")
    }

    @Test
    fun todayIsTheCalendarDateInTheWorkshopZone() {
        val now = Instant.parse("2026-12-17T20:45:00Z")
        assertEquals(LocalDate.of(2026, 12, 18), WorkshopDates.today("Asia/Kolkata", now))
        assertEquals(LocalDate.of(2026, 12, 17), WorkshopDates.today("UTC", now))
    }

    @Test
    fun handoverCountdownUsesWorkshopCalendarDays() {
        val now = Instant.parse(instant)
        val due = LocalDate.of(2026, 12, 18)
        val zone = "Asia/Kolkata"
        assertEquals(-5L, WorkshopDates.handoverDays(due.minusDays(5), JobStatus.InProgress, zone, now))
        assertEquals(0L, WorkshopDates.handoverDays(due, JobStatus.Open, zone, now))
        assertEquals(1L, WorkshopDates.handoverDays(due, JobStatus.Open, "UTC", now))
        assertEquals(3L, WorkshopDates.handoverDays(due.plusDays(3), JobStatus.Open, zone, now))
        assertEquals(null, WorkshopDates.handoverDays(null, JobStatus.Open, zone, now))
        assertEquals(null, WorkshopDates.handoverDays(due, JobStatus.WorkComplete, zone, now))
    }

    @Test
    fun overdueNeedsAPastDateAndAnUnfinishedJob() {
        val now = Instant.parse("2026-12-17T20:45:00Z")
        val zone = "Asia/Kolkata"
        assertTrue(WorkshopDates.isHandoverOverdue("2026-12-17", JobStatus.InProgress, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue("2026-12-17", JobStatus.InProgress, "UTC", now))
        assertFalse(WorkshopDates.isHandoverOverdue("2026-12-18", JobStatus.Open, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue("2026-12-01", JobStatus.WorkComplete, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue("2026-12-01", JobStatus.Delivered, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue("2026-12-01", JobStatus.Cancelled, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue(null, JobStatus.Open, zone, now))
        assertFalse(WorkshopDates.isHandoverOverdue("garbage", JobStatus.Open, zone, now))
    }
}

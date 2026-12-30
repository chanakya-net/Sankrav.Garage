package com.sankrav.garage

import com.sankrav.garage.core.text.FormatContext
import com.sankrav.garage.core.text.HistoryChange
import com.sankrav.garage.core.text.HistoryEvent
import com.sankrav.garage.core.text.JobEventKind
import com.sankrav.garage.core.text.JobFieldFormat
import com.sankrav.garage.core.text.JobHistoryFormat
import com.sankrav.garage.core.text.TextValue
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Locale

internal class JobHistoryFormatTest {
    private val authorised = FormatContext(Locale.forLanguageTag("en-IN"), "Asia/Kolkata", canSeePrices = true)
    private val mechanic = authorised.copy(canSeePrices = false)

    private fun value(
        field: String,
        raw: String?,
        context: FormatContext = authorised,
    ): String = TestStrings.render(JobFieldFormat.value(field, raw, context))

    private fun label(field: String): String = TestStrings.render(JobFieldFormat.label(field))

    @Test
    fun listsEveryJobEventKindTheServerSends() {
        val expected =
            "Opened IntakeChanged StatusChanged DelayReasonChanged AssignmentChanged NoteAdded PhotoAdded PhotoRemoved " +
                "DocumentLinkShared DocumentCodeEmailed DocumentCodeEmailFailed DocumentCodeResent DocumentOpenedByCustomer " +
                "DocumentLinkLocked DocumentLinkExpired DocumentLinkDeletedAfterDelivery DocumentLinkRevoked LineAdded " +
                "LineChanged LineRemoved EstimateCreated ApprovalRequestSent ApprovalRequestResent ApprovalRequestCancelled " +
                "ApprovalRequestReplaced ApprovalRequestOpened ApprovalRequestLocked ApprovalRequestExpired ApprovalEmailFailed " +
                "ApprovalRecorded WorkRecorded WorkCorrected JobCompleted JobDelivered CustomerChanged " +
                "CustomerMessageRequested"
        assertEquals(36, JobEventKind.entries.size)
        assertEquals(expected, JobEventKind.entries.joinToString(" ") { it.name })
    }

    @Test
    fun everyKindHasATitleInAllNineLanguages() {
        for (kind in JobEventKind.entries) {
            for (directory in TestStrings.directories) {
                assertTrue("${kind.name} in $directory", TestStrings.raw(kind.title, directory).isNotBlank())
            }
        }
        assertEquals("Vehicle delivered", TestStrings.raw(JobEventKind.JobDelivered.title))
        assertEquals("Approval link sent again", TestStrings.raw(JobEventKind.ApprovalRequestResent.title))
    }

    @Test
    fun everyHistoryFieldHasALabelInAllNineLanguages() {
        val fields =
            "odometerKm fuelLevel complaint requestedWork belongings existingDamage expectedHandover workStatus delayReason " +
                "assignee customerName registrationNumber note jobNumber recipient endsAt version days reason method line " +
                "quantity kind description reasonNeeded impactIfNotDone unit unitPricePaise priceChanged estimate " +
                "approvalRequest approval differenceReason externalBillNumber completedAt name phone email vehicleMovedIn " +
                "vehicleMovedOut message messages"
        for (field in fields.split(" ")) {
            val id = JobFieldFormat.label(field).id
            assertFalse(field, TestStrings.name(id) == "jobs_history_unknown_field")
            for (directory in TestStrings.directories) {
                assertTrue("$field in $directory", TestStrings.raw(id, directory).isNotBlank())
            }
        }
    }

    @Test
    fun labelsAndValuesMirrorTheWebFixtures() {
        assertEquals("Price per unit", label("unitPricePaise"))
        assertEquals("Why it is needed", label("reasonNeeded"))
        assertEquals("Bill number", label("externalBillNumber"))
        assertEquals("₹1,800", value("unitPricePaise", "180000"))
        assertEquals("Labour", value("kind", "Labour"))
        assertEquals("Partly approved", value("approval", "PartlyApproved"))
        assertEquals("Phone call", value("method", "Phone"))
        assertEquals("Copied link", value("method", "copy"))
        assertEquals("Shared from phone", value("method", "share"))
        assertEquals("Sent on WhatsApp", value("method", "whatsapp"))
        assertEquals("5 wrong tries (locked until resend)", value("reason", "shortCodeLimit"))
        val waShared =
            JobHistoryFormat.view(
                HistoryEvent("w1", "DocumentLinkShared", "Asha", "2026-12-17T10:15:30Z", listOf(HistoryChange("method", null, "whatsapp"))),
                authorised,
            )
        assertEquals("Link sent on WhatsApp", TestStrings.render(waShared.title))
        val waCode =
            JobHistoryFormat.view(
                HistoryEvent(
                    "w2",
                    "DocumentCodeEmailed",
                    "Asha",
                    "2026-12-17T10:15:30Z",
                    listOf(HistoryChange("recipient", null, "+91 ****12")),
                ),
                authorised,
            )
        assertEquals("Access code sent on WhatsApp", TestStrings.render(waCode.title))
        assertEquals("Changed (amount hidden)", value("priceChanged", "true"))
        assertEquals("Vehicle received", value("message", "JobReceived"))
        assertEquals("WhatsApp messages", label("messages"))
        assertEquals("Allowed", value("messages", "yes"))
        assertEquals("Not allowed", value("messages", "no"))
        assertEquals("Not recorded", value("messages", null))
        assertEquals("Front brake pads", value("line", "Front brake pads"))
    }

    @Test
    fun priceIsRupeesOnlyWhenAuthorised() {
        assertEquals("₹12.50", value("unitPricePaise", "1250"))
        assertEquals("Changed (amount hidden)", value("unitPricePaise", "1250", mechanic))
        assertEquals("Changed (amount hidden)", value("unitPricePaise", "not a number", mechanic))
        assertEquals("not a number", value("unitPricePaise", "not a number"))
    }

    @Test
    fun priceChangedIsRedactedWithoutEitherAmount() {
        val event =
            HistoryEvent("e1", "LineChanged", "Asha", "2026-12-17T10:15:30Z", listOf(HistoryChange("priceChanged", "100000", "250000")))
        val change = JobHistoryFormat.view(event, authorised).changes.single()
        assertTrue(change.redacted)
        assertEquals("Price", TestStrings.render(change.label))
        for (text in listOf(TestStrings.render(change.from), TestStrings.render(change.to))) {
            assertEquals("Changed (amount hidden)", text)
        }
    }

    @Test
    fun statusDelayFuelOdometerAndRegistrationReadInPlainWords() {
        assertEquals("In progress", value("workStatus", "InProgress"))
        assertEquals("Status", label("Status"))
        assertEquals("Waiting for parts", value("delayReason", "WaitingForParts"))
        assertEquals("No delay", value("delayReason", "None"))
        assertEquals("Fuel 5 of 8", value("fuelLevel", "5"))
        assertEquals("74,444 km", value("odometerKm", "74444"))
        assertEquals("7,44,440 km", value("odometerKm", "744440"))
        assertEquals("KA 01 AB 1234", value("registrationNumber", "ka 01  ab 1234"))
        assertEquals("Mystery", value("workStatus", "Mystery"))
    }

    @Test
    fun datesAndLockReasonsAreLocalised() {
        assertEquals("17 Dec 2026", value("expectedHandover", "2026-12-17"))
        assertEquals("17 Dec 2026", value("endsAt", "2026-12-17T10:00:00Z"))
        assertEquals("17 Dec 2026", value("completedAt", "2026-12-17T23:30:00+05:30"))
        assertEquals("10 wrong tries (1 hour lock)", value("reason", "hourlyLimit"))
        assertEquals("custom text", value("reason", "custom text"))
        assertEquals("Not a date", value("expectedHandover", "Not a date"))
    }

    @Test
    fun missingValuesReadAsNotRecordedAndNoAssigneeAsUnassigned() {
        assertEquals("Not recorded", value("complaint", null))
        assertEquals("Not recorded", value("complaint", "   "))
        assertEquals("Unassigned", value("assignee", null))
        assertEquals("Meera", value("assignee", "Meera"))
    }

    @Test
    fun fieldNamesNormaliseFromAliasesAndDottedPaths() {
        assertEquals("complaint", JobFieldFormat.normalizeField("intake.Complaint"))
        assertEquals("workStatus", JobFieldFormat.normalizeField("Status"))
        assertEquals("assignee", JobFieldFormat.normalizeField("AssigneeName"))
        assertEquals("fuelLevel", JobFieldFormat.normalizeField("FuelLevel"))
        assertEquals("unitPricePaise", JobFieldFormat.normalizeField("UnitPrice"))
        assertEquals("somethingNew", JobFieldFormat.normalizeField("SomethingNew"))
    }

    @Test
    fun unknownFieldsGetASafeGenericLabel() {
        assertEquals("Other detail", label("internalSecret"))
        assertEquals(TextValue.Literal("x"), JobFieldFormat.value("internalSecret", "x", authorised))
    }

    @Test
    fun firstValuesHaveNothingToStrikeThrough() {
        val opened =
            JobHistoryFormat.view(
                HistoryEvent("o", "Opened", "Asha", "2026-12-17T10:15:30Z", listOf(HistoryChange("odometerKm", null, "42000"))),
                authorised,
            )
        val changed =
            JobHistoryFormat.view(
                HistoryEvent("c", "IntakeChanged", "Asha", "2026-12-17T10:15:30Z", listOf(HistoryChange("odometerKm", "41000", ""))),
                authorised,
            )
        assertFalse(opened.changes.single().hadValue)
        assertTrue(changed.changes.single().hadValue)
    }

    @Test
    fun timelineIsNewestFirstInWorkshopTimeWithUnknownKindsSafe() {
        val events =
            listOf(
                HistoryEvent("a", "Opened", "Asha", "2026-12-17T10:15:30Z", emptyList()),
                HistoryEvent("b", "FutureKind", null, "2026-12-17T20:45:00Z", listOf(HistoryChange("Status", "Open", "InProgress"))),
            )
        val timeline = JobHistoryFormat.timeline(events, authorised)
        assertEquals(listOf("b", "a"), timeline.map { it.id })
        assertNull(timeline[0].kind)
        assertEquals("Job updated", TestStrings.render(timeline[0].title))
        assertEquals(listOf("18 Dec 2026", "17 Dec 2026"), timeline.map { it.day })
        assertEquals(listOf("02:15", "15:45"), timeline.map { it.time })
        assertEquals("Job opened", TestStrings.render(timeline[1].title))
        val change = timeline[0].changes.single()
        assertEquals("Open", TestStrings.render(change.from))
        assertEquals("In progress", TestStrings.render(change.to))
    }

    @Test
    fun valuesStayLocalisedInEveryLanguage() {
        val status = JobFieldFormat.value("workStatus", "Delivered", authorised)
        val texts = TestStrings.directories.map { TestStrings.render(status, it) }
        assertEquals(TestStrings.directories.size, texts.toSet().size)
        assertTrue(texts.all { it.isNotBlank() })
    }
}

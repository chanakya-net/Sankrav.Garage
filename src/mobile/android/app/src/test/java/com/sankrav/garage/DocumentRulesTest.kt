package com.sankrav.garage

import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.documents.DocumentKind
import com.sankrav.garage.core.documents.DocumentLinkDto
import com.sankrav.garage.core.documents.DocumentRules
import com.sankrav.garage.core.documents.LinkStatus
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

internal class DocumentRulesTest {
    private val now = Instant.parse("2026-12-18T00:00:00Z")

    private fun link(json: String) = garageJson.decodeFromString<DocumentLinkDto>(json)

    @Test
    fun endedStatesWinOverLocksAndOnlyLiveLinksAreActionable() {
        val active = link(linkJson())
        assertEquals(LinkStatus.Active, DocumentRules.status(active, now))
        assertTrue(DocumentRules.live(active, now))
        val locked = link(linkJson(locked = true, untilResend = true))
        assertEquals(LinkStatus.Locked, DocumentRules.status(locked, now))
        assertTrue(DocumentRules.lockedUntilResend(locked))
        val revoked = link(linkJson(revoked = "2026-12-17T00:00:00Z", locked = true))
        assertEquals(LinkStatus.Revoked, DocumentRules.status(revoked, now))
        assertFalse(DocumentRules.live(revoked, now))
        val expired = link(linkJson(ends = "2026-12-17T00:00:00Z", locked = true))
        assertEquals(LinkStatus.Expired, DocumentRules.status(expired, now))
        assertFalse(DocumentRules.live(expired, now))
    }

    @Test
    fun fileNamesMatchTheServerAndNeverCarryUnsafeCharacters() {
        assertEquals("intake-receipt-J-0042-v3.pdf", DocumentRules.fileName(DocumentKind.Intake, "J-0042", 3))
        assertEquals("estimate-job-v1.pdf", DocumentRules.fileName(DocumentKind.Estimate, "../", 1))
        assertEquals("completion-summary-A1-v2.pdf", DocumentRules.fileName(DocumentKind.Completion, "A/1", 2))
        assertEquals("intake-receipt-J7-v1.pdf", DocumentRules.fileName(DocumentKind.Unknown, "J7", 1))
    }

    @Test
    fun formRulesMatchTheServerLimits() {
        assertFalse(DocumentRules.validDays(0))
        assertTrue(DocumentRules.validDays(1))
        assertTrue(DocumentRules.validDays(60))
        assertFalse(DocumentRules.validDays(61))
        assertFalse(DocumentRules.validDays(null))
        assertTrue(DocumentRules.validEmail(" ravi@example.test "))
        assertFalse(DocumentRules.validEmail("ravi@example"))
        assertEquals("ta-IN", DocumentRules.language("TA-in"))
        assertEquals("en-IN", DocumentRules.language("fr-FR"))
        assertEquals("en-IN", DocumentRules.language(null))
    }
}

package com.sankrav.garage

import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.features.jobs.HeaderOffset
import com.sankrav.garage.features.notes.offersActions
import com.sankrav.garage.features.notes.retryAllowed
import com.sankrav.garage.features.work.reasonInvalid
import com.sankrav.garage.features.work.reasonNeeded
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

internal class EvidenceControlsTest {
    private fun item(
        type: OutboxType,
        state: OutboxState,
        attempts: Int = 0,
        code: String? = null,
    ) = OutboxItem("item", "owner", "member", "job-b", type, state, 0L, attemptCount = attempts, errorCode = code)

    @Test
    fun freshQueueItemsOfferNoActionsForNotesOrPhotos() {
        for (type in OutboxType.entries) {
            assertFalse(item(type, OutboxState.WAITING).offersActions())
            assertTrue(item(type, OutboxState.WAITING, attempts = 1).offersActions())
            assertTrue(item(type, OutboxState.FAILED, attempts = 1).offersActions())
            assertTrue(item(type, OutboxState.BLOCKED).offersActions())
            assertFalse(item(type, OutboxState.UPLOADING, attempts = 1).offersActions())
        }
    }

    @Test
    fun closedFailureBlocksRetryWhileItsJobIsNotOnScreen() {
        val closed = item(OutboxType.PHOTO, OutboxState.FAILED, attempts = 1, code = "Job.Closed")
        // Another job, or the job list, is open: nothing has been seen for job-b since it failed.
        assertFalse(retryAllowed(closed, observedLock = null))
        assertFalse(retryAllowed(closed, observedLock = true))
        // The job was seen reopened, so the same item may be tried again.
        assertTrue(retryAllowed(closed, observedLock = false))
        val network = item(OutboxType.PHOTO, OutboxState.FAILED, attempts = 1, code = null)
        assertTrue(retryAllowed(network, observedLock = null))
        assertFalse(retryAllowed(network, observedLock = true))
        assertFalse(retryAllowed(item(OutboxType.PHOTO, OutboxState.FAILED, 1, "Photo.TooLarge"), observedLock = false))
    }

    @Test
    fun shrinkingHeaderPullsStaleOffsetBack() {
        val header = HeaderOffset()
        header.measured(500)
        assertEquals(-500f, header.consume(-800f))
        header.measured(200)
        assertEquals(-200f, header.offset)
        // A downward drag moves the header at once and never reports more than it was given.
        assertEquals(100f, header.consume(100f))
        assertEquals(-100f, header.offset)
        assertEquals(100f, header.consume(400f))
        assertEquals(0f, header.offset)
    }

    @Test
    fun differingTotalAsksForReasonBeforeCompletion() {
        val blank = FinishDraft(delivery = false, bill = "")
        assertTrue(blank.reasonNeeded(differs = true))
        assertFalse(blank.reasonNeeded(differs = false))
        assertFalse(blank.copy(delivery = true).reasonNeeded(differs = true))
        assertFalse(blank.copy(reason = "Extra part").reasonNeeded(differs = true))
        assertFalse(blank.reasonInvalid)
        assertTrue(blank.copy(reason = " ab ").reasonInvalid)
        assertFalse(blank.copy(reason = "abc").reasonInvalid)
    }
}

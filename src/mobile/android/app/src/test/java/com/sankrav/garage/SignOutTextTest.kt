package com.sankrav.garage

import com.sankrav.garage.core.auth.PendingWork
import com.sankrav.garage.core.text.TextValue
import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.Locale

/** Every combination of drafts, unconfirmed jobs and queued uploads in the sign-out warning. */
internal class SignOutTextTest {
    private val india = Locale.forLanguageTag("en-IN")
    private val body = TextValue.Resource(R.string.sign_out_confirm_body)
    private val drafts = TextValue.Resource(R.string.sign_out_drafts_warning)

    private fun jobs(count: String) = TextValue.Resource(R.string.sign_out_unconfirmed_jobs, listOf(count))

    @Test
    fun eachCombinationSaysExactlyWhatHappens() {
        val queue = TextValue.Resource(R.string.sign_out_queue_summary, listOf("0", "3", "0", "1", "0"))
        val resume = TextValue.Resource(R.string.sign_out_resume_note)
        val cases =
            listOf(
                null to listOf(body, drafts),
                PendingWork() to listOf(body),
                PendingWork(drafts = 1) to listOf(body, drafts),
                PendingWork(unresolvedOperations = 2) to listOf(body, jobs("2")),
                PendingWork(drafts = 1, unresolvedOperations = 1) to listOf(body, jobs("1"), drafts),
                PendingWork(queued = 3, failed = 1) to listOf(body, queue, resume),
                PendingWork(drafts = 2, unresolvedOperations = 2, queued = 3, failed = 1) to listOf(body, jobs("2"), queue, resume, drafts),
            )
        for ((work, expected) in cases) assertEquals("$work", expected, signOutText(work, india))
    }

    @Test
    fun includesPreparationAndInFlightWorkFromAllParticipants() {
        val work = PendingWork(preparing = 2, uploading = 3) + PendingWork(blocked = 4, preparing = 1)
        val counts = TextValue.Resource(R.string.sign_out_queue_summary, listOf("3", "0", "3", "0", "4"))
        assertEquals(listOf(body, counts, TextValue.Resource(R.string.sign_out_resume_note)), signOutText(work, india))
    }

    @Test
    fun unconfirmedWorkIsNotCountedAsAdditionalIntake() {
        val work = PendingWork(unresolvedOperations = 3, unresolvedWork = 2)
        val changes = TextValue.Resource(R.string.sign_out_unconfirmed_work, listOf("2"))
        assertEquals(listOf(body, jobs("1"), changes), signOutText(work, india))
    }

    @Test
    fun countsUseTheLocaleDigitGrouping() {
        assertEquals(listOf(body, jobs("1,234")), signOutText(PendingWork(unresolvedOperations = 1_234), Locale.US))
        assertEquals(listOf(body, jobs("12,34,567")), signOutText(PendingWork(unresolvedOperations = 1_234_567), india))
    }
}

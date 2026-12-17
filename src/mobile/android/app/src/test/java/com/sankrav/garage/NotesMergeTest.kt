package com.sankrav.garage

import com.sankrav.garage.core.api.JobNoteDto
import com.sankrav.garage.core.api.StaffUser
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.WorkshopSummary
import com.sankrav.garage.core.auth.Account
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.outbox.OutboxItem
import com.sankrav.garage.core.outbox.OutboxState
import com.sankrav.garage.core.outbox.OutboxType
import com.sankrav.garage.features.notes.pendingNotes
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.Instant

internal class NotesMergeTest {
    private val shop = WorkshopSummary("shop", "Workshop", WorkshopRole.Mechanic, "member")
    private val ws = Workspace(Account(StaffUser("user", "Test"), listOf(shop)), shop, 1)
    private val item = OutboxItem("n", "user:shop", "member", "job", OutboxType.NOTE, OutboxState.WAITING, 1L, noteBody = "Part fitted")
    private val note = JobNoteDto("n", "Part fitted", "member", "Test", Instant.EPOCH)

    @Test
    fun onlyIdenticalConfirmedNotesMergeAndConflictsRemainReviewable() {
        val queue = listOf(item)
        assertEquals(emptyList<OutboxItem>(), pendingNotes(queue, listOf(note), "job", ws))
        for (conflict in listOf(note.copy(memberId = "other"), note.copy(body = "Changed"), note.copy(id = "new"))) {
            assertEquals(queue, pendingNotes(queue, listOf(conflict), "job", ws))
        }
    }

    @Test
    fun onlyTheActiveMembershipAndSelectedJobAreVisible() {
        val rows =
            listOf(
                item,
                item.copy(jobId = "other"),
                item.copy(ownerKey = "other:shop"),
                item.copy(ownerKey = "user:other"),
                item.copy(memberId = "replacement"),
                item.copy(itemType = OutboxType.PHOTO),
            )
        assertEquals(listOf(item), pendingNotes(rows, emptyList(), "job", ws))
    }
}

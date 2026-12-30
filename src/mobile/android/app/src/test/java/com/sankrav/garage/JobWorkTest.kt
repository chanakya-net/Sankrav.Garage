package com.sankrav.garage

import com.sankrav.garage.core.api.AuthSessionResponse
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.Account
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.work.AnswerDraft
import com.sankrav.garage.core.work.EntryDraft
import com.sankrav.garage.core.work.FavouriteDto
import com.sankrav.garage.core.work.FinishDraft
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.core.work.ItemEditor
import com.sankrav.garage.core.work.JobWorkDto
import com.sankrav.garage.core.work.RemoveItem
import com.sankrav.garage.core.work.WorkCommands
import com.sankrav.garage.core.work.WorkRules
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

internal fun workJson(
    revision: Int = 2,
    prices: Boolean = true,
): String =
    """
    {"jobId":"$JOB_ID","jobNumber":"J-0042","revision":$revision,"workStatus":"InProgress","approvalState":"None",
     "timeZone":"Asia/Kolkata","customerHasEmail":true,"customerPhoneUsable":true,
     "permissions":{"canEditLines":true,"canSeePrices":$prices,"canSetPrices":$prices,"canSendForApproval":$prices,
        "canRecordApproval":true,"canCompleteAndDeliver":true,"canEditCustomer":true},
     "lines":[{"id":"line","kind":"Part","description":"Pads","unit":"set","plannedQuantity":"1","isPriced":true,
        "usedQuantity":"0.5","status":"NeedsApproval","need":"NewLine","attention":"UsedWithoutApproval",
        "proposedBy":"$MEMBER_A","proposedByName":"Mechanic","reasonNeeded":"Worn to 2mm","impactIfNotDone":"Longer stop",
        "entries":[],"updatedAt":"2026-12-01T01:02:03.1234567Z"}],
     "estimates":[{"documentId":"doc","version":3,"needsApprovalCount":1,"createdAt":"2026-12-01T01:02:03.1234567Z",
        "createdByName":"Owner","approvalLineIds":["line"]}],
     "requests":[{"id":"request","documentId":"doc","estimateVersion":3,"status":"Expired","recipientEmailMasked":"m***",
        "emailStatus":"Sent","sentAt":"2026-12-01T01:02:04Z","expiresAt":"2026-12-02T01:02:04Z","failedIdentityChecks":0,
        "sentBy":"$MEMBER_B","sentByName":"Owner","senderChangedContact":false,"canResend":true,"canCancel":true}],
     "approvals":[],"handover":{}}
    """.trimIndent()

internal class JobWorkTest {
    private val work = garageJson.decodeFromString<JobWorkDto>(workJson())
    private val line = work.lines.single()
    private val request = work.requests.single()
    private val desk = workspace("Adviser")
    private val mechanic = workspace("Mechanic")

    private fun workspace(role: String): Workspace {
        val active = workshopJson(WORKSHOP_A, MEMBER_A, role)
        val session = garageJson.decodeFromString<AuthSessionResponse>(sessionJson("a", "r", "s", active, role))
        return Workspace(Account(session.user, session.workshops), checkNotNull(session.activeWorkshop), 1)
    }

    private fun commands(dto: JobWorkDto) = WorkCommands(WorkRules(dto, desk), emptyList())

    @Test
    fun aFrozenRequestNeverBypassesCurrentPermissions() {
        val hidden = garageJson.decodeFromString<JobWorkDto>(workJson(prices = false))
        val active = WorkRules(hidden, mechanic)
        assertFalse(active.mayRetry(CommandType.Estimate))
        assertFalse(active.mayRetry(CommandType.Completion))
        assertTrue(active.mayRetry(CommandType.WorkEntry))
        val closed = WorkRules(work.copy(workStatus = JobWorkStatus.Delivered), desk)
        assertFalse(CommandType.entries.any(closed::mayRetry))
    }

    @Test
    fun staleEstimatesDisableEveryDecisionPathAndResend() {
        val rules = WorkRules(work, desk)
        assertTrue(rules.canRecord)
        assertTrue(rules.canResend(request))
        assertFalse(rules.canEmail)
        assertFalse(rules.canMake)
        val changes =
            listOf(
                emptyList(),
                listOf(line.copy(id = "new")),
                listOf(line.copy(status = "Covered")),
                listOf(line.copy(updatedAt = line.updatedAt.plusNanos(1))),
                listOf(line, line.copy(id = "new")),
            )
        for (lines in changes) {
            val stale = WorkRules(work.copy(lines = lines), desk)
            assertTrue(stale.canMake)
            assertFalse(stale.canResend(request))
            assertFalse(stale.canRecord)
            assertFalse(stale.canEmail)
        }
    }

    @Test
    fun pendingShortcutOnlyShowsForAnUnansweredCurrentLink() {
        val sent = request.copy(status = "Sent")
        val active = work.copy(requests = listOf(sent))
        assertEquals(sent, WorkRules(active, desk).pendingLink)
        assertNull(WorkRules(work, desk).pendingLink)
        assertNull(WorkRules(active.copy(lines = emptyList()), desk).pendingLink)
        assertNull(WorkRules(active.copy(requests = listOf(sent.copy(documentId = "old"))), desk).pendingLink)
        val answered = work.estimates.single().copy(decision = "PartlyApproved")
        assertNull(WorkRules(active.copy(estimates = listOf(answered)), desk).pendingLink)
    }

    @Test
    fun eligibleContactAndMatchingOpenRequestControlSending() {
        val fresh = work.copy(requests = emptyList())
        assertTrue(WorkRules(fresh, desk).canEmail)
        assertFalse(WorkRules(fresh.copy(openRequest = request), desk).canEmail)
        assertTrue(WorkRules(fresh.copy(openRequest = request.copy(documentId = "old")), desk).canEmail)
        assertFalse(WorkRules(fresh.copy(customerPhoneUsable = false), desk).canEmail)
        assertFalse(WorkRules(fresh.copy(customerHasEmail = false), desk).canEmail)
        assertTrue(WorkRules(fresh.copy(customerHasEmail = false, customerGetsWhatsApp = true), desk).canEmail)
        assertFalse(WorkRules(work, mechanic).canCancel(request))
        assertTrue(WorkRules(work, mechanic).canCancel(request.copy(sentBy = MEMBER_A)))
        assertFalse(WorkRules(work, mechanic).canRecord)
        assertFalse(WorkRules(work, mechanic).canComplete)
    }

    @Test
    fun optionalNotesDoNotBlockSavingOrApproval() {
        val bare = work.copy(lines = listOf(line.copy(reasonNeeded = null, impactIfNotDone = null)))
        checkNotNull(commands(bare.copy(estimates = emptyList())).estimate("ta"))
        checkNotNull(commands(bare).save(AnswerDraft("doc", name = "Asha", choices = mapOf("line" to "Approved")), "ta"))
        val item = ItemEditor().item.copy(description = "Filter", quantity = "2", enteredTotal = "350.50")
        val body = checkNotNull(commands(work).save(ItemEditor(item = item), "en")?.body)
        assertTrue(body.contains(""""unitPricePaise":17525"""))
        assertTrue(item.copy(reason = "Worn").valid(false, true))
        assertEquals(70100L, item.copy(quantity = "0.5").paise)
        assertFalse(item.copy(quantity = "3", enteredTotal = "100").valid(false, true))
        assertEquals("350.50", item.copy(enteredTotal = null, price = "175.25").totalInput)
    }

    @Test
    fun invalidReasonsAndWrongApprovalTargetsAreBlocked() {
        val missing = work.copy(lines = listOf(line.copy(impactIfNotDone = "x".repeat(501))))
        assertNull(commands(missing.copy(estimates = emptyList())).estimate("ta"))
        val draft = AnswerDraft("doc", name = "Asha", choices = mapOf("line" to "Approved"))
        assertNull(commands(missing).save(draft, "ta"))
        assertNull(commands(work).save(draft.copy(documentId = "old"), "ta"))
        assertNull(commands(work).save(draft.copy(choices = emptyMap()), "ta"))
        val body = checkNotNull(commands(work).save(draft, "ta")?.body)
        assertTrue(body.contains(""""method":"Phone""""))
        assertTrue(body.contains(""""jobLineId":"line""""))
    }

    @Test
    fun favouritePriceCannotLeakOrSurviveChangingTheItem() {
        val favourite = FavouriteDto("f", "Part", "Pads", null, null, "set", 35050)
        val item = ItemDraft.favourite(favourite, prices = true)
        val list = listOf(favourite)
        assertEquals("f", item.linked(list, true))
        assertNull(item.copy(price = "0").linked(list, true))
        assertNull(item.copy(unit = "pc").linked(list, true))
        assertNull(item.copy(description = "Pads B").linked(list, true))
        assertNull(item.copy(kind = "Labour").linked(list, true))
        val hidden = garageJson.decodeFromString<JobWorkDto>(workJson(prices = false))
        val actions = WorkCommands(WorkRules(hidden, mechanic), list)
        val body = checkNotNull(actions.save(ItemEditor(item), "en")?.body)
        assertFalse(body.contains("unitPrice"))
        assertTrue(body.contains(""""favouriteId":"f""""))
    }

    @Test
    fun usageSuggestsOnlyTheUnrecordedQuantityAndRespectsEdits() {
        val fresh = line.copy(status = "Covered", plannedQuantity = "2.500", usedQuantity = "0")
        val draft = EntryDraft.usage(fresh)
        assertEquals("2.5", draft.quantity)
        assertTrue(draft.valid(fresh))
        val partial = fresh.copy(usedQuantity = "1.25")
        assertEquals("1.25", draft.refresh(partial).quantity)
        assertEquals("", draft.refresh(fresh.copy(usedQuantity = "2.5")).quantity)
        assertEquals("", draft.refresh(fresh.copy(usedQuantity = "3")).quantity)
        val manual = draft.copy(quantity = "0.5", suggested = false)
        assertEquals(manual, manual.refresh(partial))
        assertFalse(draft.valid(fresh.copy(status = "Declined")))
        assertEquals("1.25", EntryDraft.correction(fresh).refresh(partial).quantity)
    }

    @Test
    fun entriesHaveDistinctKeysAndRequireCurrentApproval() {
        val use = EntryDraft("line", quantity = "1.250")
        val approved = line.copy(status = "Covered")
        val actions = commands(work.copy(lines = listOf(approved)))
        val first = checkNotNull(actions.save(use, "en")?.operation)
        val second = checkNotNull(actions.save(use, "en")?.operation)
        assertNotEquals(first.id, second.id)
        assertTrue(first.body.contains(""""quantity":"1.25""""))
        assertFalse(use.copy(quantity = "-1").valid(approved))
        assertFalse(use.valid(line.copy(status = "Declined")))
        val correction = EntryDraft.correction(line).copy(quantity = "0")
        assertTrue(correction.valid(approved))
        val unused = approved.copy(usedQuantity = "0")
        assertFalse(EntryDraft.correction(unused).copy(quantity = "1").valid(unused))
        for (status in listOf("NeedsApproval", "Declined", "NotPriced", "Unknown")) {
            val changed = commands(work.copy(lines = listOf(line.copy(status = status))))
            assertNull(changed.save(use, "en"))
            if (status == "Unknown") assertNull(changed.save(correction, "en")) else assertNotNull(changed.save(correction, "en"))
            assertNull(changed.save(correction.copy(quantity = "1"), "en"))
        }
        assertFalse(correction.copy(quantity = "-0.501").valid(approved))
        assertFalse(EntryDraft.correction(line).valid(approved))
        assertTrue(checkNotNull(actions.save(correction, "en")?.operation).body.contains(""""quantity":"-0.5""""))
        assertTrue(correction.copy(reason = "  a ").valid(approved))
    }

    @Test
    fun completionAndDeliveryRespectServerTotalsAndFreshness() {
        val different = work.copy(approvedTotalPaise = 100, actualTotalPaise = 50)
        val draft = FinishDraft(false, bill = " 41 ")
        assertNull(commands(different).save(draft, "te"))
        val complete = checkNotNull(commands(different).save(draft.copy(reason = "Removed work"), "te"))
        assertTrue(checkNotNull(complete.body).contains(""""language":"te-IN""""))
        val done = work.copy(workStatus = JobWorkStatus.WorkComplete)
        val delivery = draft.copy(delivery = true)
        assertNull(commands(done).save(delivery, "en"))
        val handover = done.handover.copy(completedAt = line.updatedAt, latestCompletionDocumentId = "done", externalBillNumber = "41")
        val current = done.copy(handover = handover)
        val deliver = checkNotNull(commands(current).save(delivery, "en"))
        assertEquals("""{"expectedRevision":2,"externalBillNumber":"41"}""", deliver.body)
        assertNull(commands(current).save(delivery.copy(bill = "42"), "en"))
        assertNull(commands(current).save(delivery.copy(bill = ""), "en"))
        val withoutBill = current.copy(handover = handover.copy(externalBillNumber = null))
        assertNull(commands(withoutBill).save(delivery, "en"))
        assertNotNull(commands(withoutBill).save(delivery.copy(bill = ""), "en"))
        assertNull(commands(current.copy(workStatus = JobWorkStatus.Delivered)).save(delivery, "en"))
        assertNull(commands(current.copy(workStatus = JobWorkStatus.InProgress)).save(delivery, "en"))
    }

    @Test
    fun reapplicationKeepsUneditedFieldsAndDeleteCarriesRevision() {
        val original = ItemDraft.line(line, true)
        val current = original.copy(price = "4", description = "Front pads")
        val changed = original.copy(quantity = "3")
        val rebased = changed.rebase(original, current)
        assertEquals(current.copy(quantity = "3"), rebased)
        val delete = checkNotNull(commands(work).save(RemoveItem(line.id), "en"))
        assertEquals(Verb.Delete, delete.verb)
        assertEquals("""{"expectedRevision":2}""", delete.body)
        assertNotNull(commands(work).save(ItemEditor(original, rebased, line.id), "en"))
    }

    @Test
    fun preserveTotalsAndExplicitClearsWhenEditing() {
        val original = ItemDraft.line(line.copy(favouriteId = "example"), true)
        val revised = original.copy(enteredTotal = "2800", reason = "", impact = "")
        val rebased = revised.rebase(original, original.copy(quantity = "2", description = "Other"))
        assertEquals("Other", rebased.description)
        assertEquals(original.quantity, rebased.quantity)
        assertEquals(revised.paise, rebased.paise)
        assertTrue(revised.payload(2, true, emptyList()).toString().contains(""""reasonNeeded":"""""))
        assertFalse(revised.copy(quantity = "0.5", enteredTotal = "60000000").rateInRange)
        assertEquals(10000000000L, revised.copy(quantity = "2", enteredTotal = "200000000").paise)
        assertEquals("set", ItemEditor(original, lineId = line.id).unitFor("Part"))
        val large = line.copy(usedQuantity = "100002")
        assertTrue(EntryDraft.correction(large).copy(quantity = "100000").valid(large))
        assertFalse(EntryDraft.correction(large).copy(quantity = "0").valid(large))
    }

    @Test
    fun customerDeclineBlocksPreviouslyOpenedLineActions() {
        val refreshed = commands(work.copy(lines = listOf(line.copy(status = "Declined"))))
        val original = ItemDraft.line(line, true)
        assertNull(refreshed.save(ItemEditor(original, original.copy(quantity = "2"), line.id), "en"))
        assertNull(refreshed.save(RemoveItem(line.id), "en"))
        assertNull(refreshed.save(EntryDraft.usage(line), "en"))
    }

    @Test
    fun linkedLineKeepsItsFavouriteBeforePickerLoadsUnlessMatchingFieldsChange() {
        val linked = line.copy(favouriteId = "fav", unitPricePaise = 100L)
        val command = commands(work.copy(lines = listOf(linked)))
        val original = ItemDraft.line(linked, true)
        val changed = ItemEditor(original, original.copy(quantity = "5"), line.id)
        assertTrue(checkNotNull(command.save(changed, "en")?.body).contains(""""favouriteId":"fav""""))
        val unlinked = changed.copy(item = changed.item.copy(price = "5"))
        assertTrue(checkNotNull(command.save(unlinked, "en")?.body).contains(""""favouriteId":null"""))
    }

    @Test
    fun customerPermissionRequiresBothRoleAndPermissionAndServerRequestOrderIsPreserved() {
        val closed = work.copy(workStatus = JobWorkStatus.Delivered)
        assertTrue(WorkRules(closed, desk).canEditCustomer)
        assertFalse(WorkRules(work, mechanic).canEditCustomer)
        assertFalse(WorkRules(work.copy(permissions = work.permissions.copy(canEditCustomer = false)), desk).canEditCustomer)
        val latest = request.copy(id = "latest", sentAt = request.sentAt.minusSeconds(1))
        val ordered = work.copy(requests = listOf(latest, request), openRequest = request)
        assertEquals(listOf(latest, request), WorkRules(ordered, desk).requests)
    }

    @Test
    fun workCompleteLocksAllRolesEvenWithPermissiveServerFlags() {
        val summary = work.handover.copy(completedAt = line.updatedAt, latestCompletionDocumentId = "done")
        val done = work.copy(workStatus = JobWorkStatus.WorkComplete, handover = summary)
        for (role in listOf("Owner", "Manager", "Adviser", "Mechanic")) {
            val rules = WorkRules(done, workspace(role))
            assertFalse(rules.open)
            assertFalse(rules.canComplete)
            assertFalse(rules.canEdit)
            assertFalse(rules.setPrices)
            assertFalse(rules.canEditCustomer)
            assertFalse(rules.canMake)
            assertFalse(rules.canSend)
            assertFalse(rules.canEmail)
            assertFalse(rules.canRecord)
            assertFalse(rules.canCancel(request))
            assertFalse(rules.canResend(request))
            assertFalse(CommandType.entries.any(rules::mayRetry))
            assertEquals(role != "Mechanic", rules.canDeliver)
        }
        val noDelivery = done.copy(permissions = done.permissions.copy(canCompleteAndDeliver = false))
        assertFalse(WorkRules(noDelivery, desk).canDeliver)
        val reopened = done.copy(workStatus = JobWorkStatus.InProgress)
        assertTrue(WorkRules(reopened, desk).canEdit)
        assertFalse(WorkRules(reopened, desk).canDeliver)
    }

    @Test
    fun completedJobNeverBuildsNewWorkCommandsOrObsoleteEstimateWarnings() {
        val done = work.copy(workStatus = JobWorkStatus.WorkComplete)
        val saved = commands(done)
        val item = ItemDraft.line(line, true)
        assertNull(saved.save(ItemEditor(item), "en"))
        assertNull(saved.save(ItemEditor(item, lineId = line.id), "en"))
        assertNull(saved.save(RemoveItem(line.id), "en"))
        assertNull(saved.save(EntryDraft(line.id, quantity = "1"), "en"))
        assertNull(saved.save(EntryDraft.correction(line).copy(quantity = "0"), "en"))
        assertNull(saved.save(AnswerDraft("doc", name = "Asha", choices = mapOf("line" to "Approved")), "en"))
        assertNull(saved.save(FinishDraft(false, bill = ""), "en"))
        assertNull(saved.request(request.id, cancel = true))
        assertNull(saved.request(request.id, cancel = false))
        assertNull(commands(done.copy(requests = emptyList())).email())
        assertNull(commands(done.copy(estimates = emptyList())).estimate("en"))
        for (status in listOf(JobWorkStatus.WorkComplete, JobWorkStatus.Delivered, JobWorkStatus.Cancelled)) {
            val historical = done.copy(workStatus = status, estimates = emptyList(), lines = listOf(line.copy(reasonNeeded = null)))
            val rules = WorkRules(historical, desk)
            assertFalse(rules.stale)
            assertTrue(rules.missing.isEmpty())
        }
    }
}

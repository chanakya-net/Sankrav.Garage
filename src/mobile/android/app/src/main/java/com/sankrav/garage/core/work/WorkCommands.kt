package com.sankrav.garage.core.work

import com.sankrav.garage.R
import com.sankrav.garage.core.api.Deadline
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.NewOperation
import com.sankrav.garage.core.db.PendingOperation
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.util.UUID

internal class WorkCommand(
    val verb: Verb,
    val path: String,
    val body: String?,
    val notice: Int,
    val operation: NewOperation? = null,
    val delivery: Boolean = false,
) {
    val document = operation?.type in setOf(CommandType.Estimate, CommandType.Completion)
    val deadline = if (document || delivery) Deadline.Document else Deadline.Standard
}

/** Only constructed by operator actions. Keys are generated after validation, never from a Composable. */
internal class WorkCommands(
    private val rules: WorkRules,
    private val favourites: List<FavouriteDto>,
) {
    private val work = rules.work
    private val job = "jobs/${work.jobId}"

    fun save(
        draft: WorkDraft,
        language: String,
    ): WorkCommand? =
        when (draft) {
            is ItemEditor -> item(draft)
            is RemoveItem -> remove(draft)
            is EntryDraft -> entry(draft)
            is AnswerDraft -> answer(draft)
            is FinishDraft -> finish(draft, language)
            else -> null
        }

    private fun item(draft: ItemEditor): WorkCommand? {
        if (!rules.canEdit || !draft.item.valid(false, rules.setPrices)) return null
        val id = draft.lineId
        val body = draft.item.payload(work.revision, rules.setPrices, linkedItems(draft))
        return when {
            id == null -> WorkCommand(Verb.Post, "$job/lines", body.toString(), R.string.work_line_added)
            work.lines.none { it.id == id } -> null
            else -> WorkCommand(Verb.Patch, "$job/lines/$id", body.toString(), R.string.work_line_saved)
        }
    }

    // An existing line carries its own link. Editing only quantity or reasons must also work before the picker loads.
    private fun linkedItems(draft: ItemEditor): List<FavouriteDto> {
        val line = work.lines.find { it.id == draft.lineId } ?: return favourites
        val id = line.favouriteId ?: return favourites
        if (favourites.any { it.id == id }) return favourites
        return favourites + FavouriteDto(id, line.kind, line.description, null, null, line.unit, line.unitPricePaise)
    }

    private fun remove(draft: RemoveItem): WorkCommand? {
        if (!rules.canEdit || work.lines.none { it.id == draft.id && it.entries.isEmpty() }) return null
        val body = buildJsonObject { put("expectedRevision", work.revision) }
        return WorkCommand(Verb.Delete, "$job/lines/${draft.id}", body.toString(), R.string.work_line_removed)
    }

    private fun entry(draft: EntryDraft): WorkCommand? {
        val line = work.lines.singleOrNull { it.id == draft.lineId } ?: return null
        if (!rules.canEdit || !draft.valid(line)) return null
        val key = UUID.randomUUID().toString()
        return keyed(CommandType.WorkEntry, key, draft.payload(key), line.id)
    }

    fun estimate(language: String): WorkCommand? {
        if (!rules.canMake || rules.missing.isNotEmpty()) return null
        val key = UUID.randomUUID().toString()
        val body =
            buildJsonObject {
                put("expectedRevision", work.revision)
                put("requestKey", key)
                put("language", documentLanguage(language))
            }
        return keyed(CommandType.Estimate, key, body)
    }

    fun email(): WorkCommand? {
        val latest = rules.latest ?: return null
        if (!rules.canEmail) return null
        return WorkCommand(Verb.Post, "estimates/${latest.documentId}/approval-requests", "{}", R.string.work_approval_sent)
    }

    fun request(
        id: String,
        cancel: Boolean,
    ): WorkCommand? {
        val request = rules.requests.singleOrNull { it.id == id } ?: return null
        val path = "approval-requests/$id"
        return when {
            cancel && rules.canCancel(request) -> WorkCommand(Verb.Delete, path, null, R.string.work_approval_cancelled)
            !cancel && rules.canResend(request) -> WorkCommand(Verb.Post, "$path/resend", "{}", R.string.work_approval_resent)
            else -> null
        }
    }

    private fun answer(draft: AnswerDraft): WorkCommand? {
        if (!rules.canRecord || rules.latest?.documentId != draft.documentId || rules.missing.isNotEmpty()) return null
        if (!draft.valid(rules.asked)) return null
        return WorkCommand(
            Verb.Post,
            "estimates/${draft.documentId}/approval",
            draft.payload(rules.asked).toString(),
            R.string.work_approval_recorded,
        )
    }

    private fun finish(
        draft: FinishDraft,
        language: String,
    ): WorkCommand? {
        if (!draft.valid(rules)) return null
        val key = if (!draft.delivery) UUID.randomUUID().toString() else null
        val bill = if (draft.delivery) work.handover.externalBillNumber.orEmpty() else draft.bill
        val body =
            buildJsonObject {
                put("expectedRevision", work.revision)
                put("externalBillNumber", bill.trim().ifEmpty { null })
                if (key != null) {
                    put("requestKey", key)
                    put("language", documentLanguage(language))
                    put("differenceReason", draft.reason.trim().ifEmpty { null })
                }
            }
        return if (key == null) {
            WorkCommand(Verb.Post, "$job/delivery", body.toString(), R.string.work_delivered, delivery = true)
        } else {
            keyed(CommandType.Completion, key, body)
        }
    }

    private fun keyed(
        type: CommandType,
        key: String,
        body: JsonObject,
        lineId: String? = null,
    ): WorkCommand? = command(NewOperation(key, type, if (lineId == null) work.jobId else "${work.jobId}/$lineId", body.toString()))

    /** A retry is always an explicit action after a fresh authenticated read of the same job. */
    fun retry(saved: PendingOperation): WorkCommand? {
        if (!saved.readable || !rules.mayRetry(saved.type)) return null
        return command(NewOperation(saved.id, saved.type, saved.targetId, saved.body))
    }

    private fun command(operation: NewOperation): WorkCommand? {
        val target = operation.targetId ?: return null
        if (target.substringBefore('/') != work.jobId) return null
        val (path, notice) =
            when (operation.type) {
                CommandType.Estimate -> "$job/estimates" to R.string.work_estimate_created
                CommandType.Completion -> "$job/completion" to R.string.work_completed
                CommandType.WorkEntry -> "$job/lines/${target.substringAfter('/')}/entries" to R.string.work_used_recorded
                CommandType.OpenJob, CommandType.IntakeReceipt -> return null
            }
        return WorkCommand(Verb.Post, path, operation.body, notice, operation)
    }
}

package com.sankrav.garage.core.work

import com.sankrav.garage.core.money.MoneyMath
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.math.RoundingMode

internal sealed interface WorkDraft

internal data class ItemDraft(
    val kind: String = "Part",
    val description: String = "",
    val unit: String = "",
    val price: String = "",
    val reason: String = "",
    val impact: String = "",
    val quantity: String = "1",
    val favouriteId: String? = null,
    val enteredTotal: String? = null,
) {
    // Preserve the original unit rate when opening a saved line or picking a favourite.
    val totalInput: String
        get() {
            enteredTotal?.let { return it }
            val rate = MoneyMath.parseRupees(price) ?: return ""
            return MoneyMath.rupeesInput(MoneyMath.lineTotalPaise(planned ?: java.math.BigDecimal.ONE, rate))
        }

    private val proposedRate: Long?
        get() {
            val total = enteredTotal ?: return MoneyMath.parseRupees(price)
            val amount = MoneyMath.parseLineTotal(total) ?: return null
            val count = planned ?: return null
            return amount
                .toBigDecimal()
                .divide(count, 0, RoundingMode.HALF_UP)
                .longValueExact()
                .takeIf { it <= MoneyMath.MAX_PAISE }
        }

    val rateInRange get() = proposedRate != null

    val paise: Long?
        get() {
            val rate = proposedRate ?: return null
            val total = enteredTotal ?: return rate
            // The API stores whole paise per unit. Never silently change the entered bill.
            return rate.takeIf { MoneyMath.lineTotalPaise(planned ?: return null, rate) == MoneyMath.parseLineTotal(total) }
        }

    val planned get() = MoneyMath.parseQuantity(quantity)?.takeIf { it.signum() > 0 }
    val validReasons get() = validReason(reason) && validReason(impact)

    fun valid(
        favourite: Boolean,
        showPrice: Boolean,
    ): Boolean =
        kind in setOf("Labour", "Part") &&
            description.trim().length in 1..200 && unit.trim().length in 1..16 && validReasons &&
            (favourite || planned != null) && (!showPrice || (!favourite && (enteredTotal ?: price).isBlank()) || paise != null)

    fun linked(
        favourites: List<FavouriteDto>,
        showPrice: Boolean,
    ): String? =
        favourites
            .firstOrNull { f ->
                f.id == favouriteId && kind == f.kind && f.description == description.trim() &&
                    f.unit == unit.trim() && (!showPrice || paise == f.unitPricePaise)
            }?.id

    fun payload(
        revision: Int?,
        showPrice: Boolean,
        favourites: List<FavouriteDto>,
    ): JsonObject =
        buildJsonObject {
            put("kind", kind)
            put("description", description.trim())
            put("unit", unit.trim())
            // A linked favourite supplies defaults for omitted notes. Send an explicit clear instead.
            put("reasonNeeded", reason.trim().takeIf { it.isNotEmpty() || favouriteId != null })
            put("impactIfNotDone", impact.trim().takeIf { it.isNotEmpty() || favouriteId != null })
            if (showPrice) put("unitPricePaise", paise)
            if (revision != null) {
                put("quantity", planned?.toPlainString())
                put("expectedRevision", revision)
                put("favouriteId", linked(favourites, showPrice))
            }
        }

    /** Only reapply fields edited by this user. A coworker's other changes survive. */
    fun rebase(
        original: ItemDraft,
        current: ItemDraft,
    ) = ItemDraft(
        if (kind != original.kind) kind else current.kind,
        if (description != original.description) description else current.description,
        if (unit != original.unit) unit else current.unit,
        if (price != original.price) price else current.price,
        if (reason != original.reason) reason else current.reason,
        if (impact != original.impact) impact else current.impact,
        if (quantity != original.quantity || enteredTotal != original.enteredTotal) quantity else current.quantity,
        if (favouriteId != original.favouriteId) favouriteId else current.favouriteId,
        if (enteredTotal != original.enteredTotal) enteredTotal else current.enteredTotal,
    )

    companion object {
        fun validReason(value: String) = value.trim().length <= 500

        fun line(
            line: JobLineDto,
            prices: Boolean,
        ) = ItemDraft(
            line.kind,
            line.description,
            line.unit,
            MoneyMath.rupeesInput(line.unitPricePaise.takeIf { prices }),
            line.reasonNeeded.orEmpty(),
            line.impactIfNotDone.orEmpty(),
            line.plannedQuantity,
            line.favouriteId,
        )

        fun favourite(
            f: FavouriteDto,
            prices: Boolean,
        ) = ItemDraft(
            f.kind,
            f.description,
            f.unit,
            MoneyMath.rupeesInput(f.unitPricePaise.takeIf { prices }),
            f.reasonNeeded.orEmpty(),
            f.impactIfNotDone.orEmpty(),
            favouriteId = f.id,
        )
    }
}

internal data class ItemEditor(
    val original: ItemDraft = ItemDraft(unit = "pc"),
    val item: ItemDraft = original,
    val lineId: String? = null,
    val picking: Boolean = false,
) : WorkDraft {
    fun unitFor(kind: String): String =
        when {
            kind == original.kind && lineId != null -> original.unit
            kind == "Part" -> "pc"
            else -> "job"
        }
}

internal data class RemoveItem(
    val id: String,
) : WorkDraft

internal data class EntryDraft(
    val lineId: String,
    val correctedFrom: String? = null,
    val quantity: String = "",
    val reason: String = "",
    val suggested: Boolean = false,
) : WorkDraft {
    companion object {
        private val CORRECTED_TOTAL = Regex("""-?\d{1,18}(?:\.\d{1,3})?""")

        fun correction(line: JobLineDto) = EntryDraft(line.id, correctedFrom = line.usedQuantity, quantity = line.usedQuantity)

        fun usage(line: JobLineDto) = EntryDraft(line.id, suggested = true).refresh(line)
    }

    // Entries add to the running quantity. Recalculate untouched suggestions after a refresh.
    fun refresh(line: JobLineDto): EntryDraft {
        if (line.id != lineId) return this
        if (correction && correctedFrom != line.usedQuantity) return correction(line).copy(reason = reason)
        if (!suggested) return this
        val planned = MoneyMath.parseQuantity(line.plannedQuantity)
        val used = line.usedQuantity.toBigDecimalOrNull()
        val remaining = if (planned != null && used != null && used.signum() >= 0) planned - used else null
        val value = if (remaining != null && remaining.signum() > 0) remaining.stripTrailingZeros().toPlainString() else ""
        return copy(quantity = value)
    }

    val correction get() = correctedFrom != null

    // The form edits the final total. The ledger accepts only the signed difference.
    val amount
        get() =
            if (correctedFrom == null) {
                MoneyMath.parseQuantity(quantity)
            } else {
                // The per-entry limit applies to the signed change, not the sum of past entries.
                val value = quantity.trim().takeIf { CORRECTED_TOTAL.matches(it) }?.toBigDecimalOrNull()
                val before = correctedFrom.toBigDecimalOrNull()
                val delta = if (value == null || before == null) null else value - before
                delta?.let { MoneyMath.parseQuantity(it.stripTrailingZeros().toPlainString()) }
            }

    val kind get() = if (correction) "Correction" else "Used"

    fun negative(line: JobLineDto): Boolean {
        val used = line.usedQuantity.toBigDecimalOrNull() ?: return true
        val delta = amount ?: return false
        return (used + delta).signum() < 0
    }

    fun valid(line: JobLineDto): Boolean {
        val delta = amount ?: return false
        return !negative(line) && reason.trim().length <= 300 &&
            if (correction) {
                line.canCorrectUsage && correctedFrom == line.usedQuantity && delta.signum() != 0 &&
                    (delta.signum() < 0 || line.canRecordUsage)
            } else {
                line.canRecordUsage && delta.signum() > 0
            }
    }

    fun payload(id: String) =
        buildJsonObject {
            put("entryId", id)
            put("quantity", amount?.toPlainString())
            put("kind", kind)
            put("reason", reason.trim().ifEmpty { null })
            put("confirmDeclined", false)
        }
}

internal data class AnswerDraft(
    val documentId: String,
    val name: String = "",
    val method: String = "Phone",
    val note: String = "",
    val choices: Map<String, String> = emptyMap(),
    val notes: Map<String, String> = emptyMap(),
) : WorkDraft {
    fun valid(lines: List<JobLineDto>): Boolean =
        name.trim().length in 1..160 && method in setOf("Phone", "InPerson", "Message") && note.trim().length <= 200 &&
            lines.size in 1..200 &&
            lines.all { choices[it.id] in setOf("Approved", "Declined") && notes[it.id].orEmpty().trim().length <= 200 }

    fun payload(lines: List<JobLineDto>) =
        buildJsonObject {
            put("approvedByName", name.trim())
            put("method", method)
            put("evidenceNote", note.trim().ifEmpty { null })
            put(
                "items",
                buildJsonArray {
                    lines.forEach { line ->
                        add(
                            buildJsonObject {
                                put("jobLineId", line.id)
                                put("decision", choices.getValue(line.id))
                                put("note", notes[line.id]?.trim()?.ifEmpty { null })
                            },
                        )
                    }
                },
            )
        }
}

internal data class FinishDraft(
    val delivery: Boolean,
    val bill: String,
    val reason: String = "",
) : WorkDraft {
    fun valid(rules: WorkRules) =
        bill.trim().length <= 40 &&
            if (delivery) {
                rules.canDeliver && bill.trim() ==
                    rules.work.handover.externalBillNumber
                        .orEmpty()
                        .trim()
            } else {
                rules.canComplete && (reason.trim().length in 3..500 || (!rules.differs && reason.isBlank()))
            }
}

internal data class ForgetDraft(
    val key: String,
) : WorkDraft

package com.sankrav.garage.core.text

import com.sankrav.garage.R

/** One structured field change from the job history, as plain strings. */
internal data class HistoryChange(
    val field: String,
    val from: String?,
    val to: String?,
)

/** One audit event from the job history, as plain strings (the API adapter maps its DTO to this). */
internal data class HistoryEvent(
    val id: String,
    val kind: String,
    val memberName: String?,
    val at: String,
    val changes: List<HistoryChange>,
)

/**
 * A field change ready to show. A [redacted] change shows no amounts: from and to both read as hidden. [hadValue] is
 * false when there was no previous value (a job being opened, a field filled in for the first time), so only [to]
 * is worth showing.
 */
internal data class HistoryChangeView(
    val label: TextValue,
    val from: TextValue,
    val to: TextValue,
    val redacted: Boolean,
    val hadValue: Boolean = true,
)

/**
 * An audit event ready to show: what happened, who did it, when and what changed. [whenText] is in the workshop time
 * zone without the zone name; the History tab names the zone once.
 */
internal data class HistoryEventView(
    val id: String,
    val kind: JobEventKind?,
    val title: TextValue.Resource,
    val who: String?,
    val whenText: String,
    val changes: List<HistoryChangeView>,
)

/** Turns job history into text for the History tab, mirroring the web's job-history component. */
internal object JobHistoryFormat {
    /** Newest first, like the web. */
    fun timeline(
        events: List<HistoryEvent>,
        context: FormatContext,
    ): List<HistoryEventView> = events.asReversed().map { view(it, context) }

    fun view(
        event: HistoryEvent,
        context: FormatContext,
    ): HistoryEventView {
        val kind = JobEventKind.fromRaw(event.kind)
        return HistoryEventView(
            id = event.id,
            kind = kind,
            title = TextValue.Resource(kind?.title ?: R.string.jobs_history_unknown_event),
            who = event.memberName,
            whenText = WorkshopDates.formatStamp(event.at, context.timeZone, context.locale),
            changes = event.changes.map { change(it, context) },
        )
    }

    private fun change(
        change: HistoryChange,
        context: FormatContext,
    ): HistoryChangeView =
        HistoryChangeView(
            label = JobFieldFormat.label(change.field),
            from = JobFieldFormat.value(change.field, change.from, context),
            to = JobFieldFormat.value(change.field, change.to, context),
            redacted = JobFieldFormat.isRedacted(change.field),
            hadValue = !change.from.isNullOrBlank(),
        )
}

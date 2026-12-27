package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import java.time.Instant

/** What a WhatsApp message to the customer is about. */
@Serializable(with = JobMessageKindSerializer::class)
internal enum class JobMessageKind {
    JobReceived,
    JobDelayed,
    VehicleReady,
    JobCancelled,
    Unknown,
}

internal object JobMessageKindSerializer :
    TolerantEnumSerializer<JobMessageKind>("JobMessageKind", JobMessageKind.entries, JobMessageKind.Unknown)

@Serializable(with = JobMessageStatusSerializer::class)
internal enum class JobMessageStatus {
    Waiting,
    Queued,
    Sent,
    Delivered,
    Read,
    Failed,
    Unconfirmed,

    /** It never left: staff stopped it while it was held back. */
    Stopped,
    Unknown,
}

internal object JobMessageStatusSerializer :
    TolerantEnumSerializer<JobMessageStatus>("JobMessageStatus", JobMessageStatus.entries, JobMessageStatus.Unknown)

/** Why a message cannot be sent now. An unknown reason still blocks the button. */
@Serializable(with = JobMessageBlockSerializer::class)
internal enum class JobMessageBlock {
    Off,
    JobClosed,
    PhoneNotIndian,
    TemplateUnavailable,
    AlreadySent,
    ConsentDeclined,
    ConsentMissing,
    NotNeeded,
    Unknown,
}

internal object JobMessageBlockSerializer :
    TolerantEnumSerializer<JobMessageBlock>("JobMessageBlock", JobMessageBlock.entries, JobMessageBlock.Unknown)

/** While [stoppableUntil] is set, the message is held back and staff can stop it. It leaves at that time. */
@Serializable
internal data class JobMessageDto(
    val id: String,
    val kind: JobMessageKind,
    val status: JobMessageStatus,
    val recipientPhone: String,
    val requestedByName: String,
    @Serializable(with = InstantSerializer::class)
    val requestedAt: Instant,
    @Serializable(with = InstantSerializer::class)
    val stoppableUntil: Instant? = null,
)

@Serializable
internal data class JobMessageOptionDto(
    val kind: JobMessageKind,
    val blocked: JobMessageBlock? = null,
)

/**
 * [recipientPhone] is where the next message would go; null when the customer's number cannot get one. The request
 * returns [recipientKey], which stands for that number, so a number changed in between is noticed.
 */
@Serializable
internal data class JobMessagesDto(
    val enabled: Boolean,
    val recipientPhone: String? = null,
    val recipientKey: String? = null,
    val options: List<JobMessageOptionDto> = emptyList(),
    val messages: List<JobMessageDto> = emptyList(),
)

/** [messageId] is made once per press and reused on retry, so a lost reply never sends the message twice. */
@Serializable
internal data class SendJobMessageRequest(
    val messageId: String,
    val kind: JobMessageKind,
    val recipientKey: String,
)

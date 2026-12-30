package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable

@Serializable(with = JobWorkStatusSerializer::class)
internal enum class JobWorkStatus {
    Draft,
    Open,
    InProgress,
    WorkComplete,
    Delivered,
    Cancelled,
    Unknown,
    ;

    val workLocked: Boolean get() = closed || this == WorkComplete

    val closed: Boolean
        get() = this == Delivered || this == Cancelled

    companion object {
        /** Workshop overview query, including finished vehicles pending handover. */
        val ACTIVE: Set<JobWorkStatus> = setOf(Open, InProgress, WorkComplete)
    }
}

internal object JobWorkStatusSerializer :
    TolerantEnumSerializer<JobWorkStatus>("JobWorkStatus", JobWorkStatus.entries, JobWorkStatus.Unknown)

@Serializable(with = JobDelayReasonSerializer::class)
internal enum class JobDelayReason {
    None,
    WaitingForApproval,
    WaitingForParts,
    Unknown,
}

internal object JobDelayReasonSerializer :
    TolerantEnumSerializer<JobDelayReason>("JobDelayReason", JobDelayReason.entries, JobDelayReason.Unknown)

@Serializable(with = JobModeSerializer::class)
internal enum class JobMode {
    Standalone,
    Unknown,
}

internal object JobModeSerializer : TolerantEnumSerializer<JobMode>("JobMode", JobMode.entries, JobMode.Unknown)

/** All 36 server event kinds. History renders [Unknown] with a safe generic label. */
@Serializable(with = JobEventKindSerializer::class)
internal enum class JobEventKind {
    Opened,
    IntakeChanged,
    StatusChanged,
    DelayReasonChanged,
    AssignmentChanged,
    NoteAdded,
    PhotoAdded,
    PhotoRemoved,
    DocumentLinkShared,
    DocumentCodeEmailed,
    DocumentCodeEmailFailed,
    DocumentCodeResent,
    DocumentOpenedByCustomer,
    DocumentLinkLocked,
    DocumentLinkExpired,
    DocumentLinkDeletedAfterDelivery,
    DocumentLinkRevoked,
    LineAdded,
    LineChanged,
    LineRemoved,
    EstimateCreated,
    ApprovalRequestSent,
    ApprovalRequestResent,
    ApprovalRequestCancelled,
    ApprovalRequestReplaced,
    ApprovalRequestOpened,
    ApprovalRequestLocked,
    ApprovalRequestExpired,
    ApprovalEmailFailed,
    ApprovalRecorded,
    WorkRecorded,
    WorkCorrected,
    JobCompleted,
    JobDelivered,
    CustomerChanged,
    CustomerMessageRequested,
    Unknown,
}

internal object JobEventKindSerializer :
    TolerantEnumSerializer<JobEventKind>("JobEventKind", JobEventKind.entries, JobEventKind.Unknown)

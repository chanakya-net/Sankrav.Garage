package com.sankrav.garage.core.text

import androidx.annotation.StringRes
import com.sankrav.garage.R

/** Every JobEventKind the server sends, in its own order (Domain/Enums/JobEnums.cs), with its history title. */
internal enum class JobEventKind(
    @param:StringRes val title: Int,
) {
    Opened(R.string.jobs_history_opened),
    IntakeChanged(R.string.jobs_history_intake_changed),
    StatusChanged(R.string.jobs_history_status_changed),
    DelayReasonChanged(R.string.jobs_history_delay_reason_changed),
    AssignmentChanged(R.string.jobs_history_assignment_changed),
    NoteAdded(R.string.jobs_history_note_added),
    PhotoAdded(R.string.jobs_history_photo_added),
    PhotoRemoved(R.string.jobs_history_photo_removed),
    DocumentLinkShared(R.string.jobs_history_document_link_shared),
    DocumentCodeEmailed(R.string.jobs_history_document_code_emailed),
    DocumentCodeEmailFailed(R.string.jobs_history_document_code_email_failed),
    DocumentCodeResent(R.string.jobs_history_document_code_resent),
    DocumentOpenedByCustomer(R.string.jobs_history_document_opened_by_customer),
    DocumentLinkLocked(R.string.jobs_history_document_link_locked),
    DocumentLinkExpired(R.string.jobs_history_document_link_expired),
    DocumentLinkDeletedAfterDelivery(R.string.jobs_history_document_link_deleted_after_delivery),
    DocumentLinkRevoked(R.string.jobs_history_document_link_revoked),
    LineAdded(R.string.jobs_history_line_added),
    LineChanged(R.string.jobs_history_line_changed),
    LineRemoved(R.string.jobs_history_line_removed),
    EstimateCreated(R.string.jobs_history_estimate_created),
    ApprovalRequestSent(R.string.jobs_history_approval_request_sent),
    ApprovalRequestResent(R.string.jobs_history_approval_request_resent),
    ApprovalRequestCancelled(R.string.jobs_history_approval_request_cancelled),
    ApprovalRequestReplaced(R.string.jobs_history_approval_request_replaced),
    ApprovalRequestOpened(R.string.jobs_history_approval_request_opened),
    ApprovalRequestLocked(R.string.jobs_history_approval_request_locked),
    ApprovalRequestExpired(R.string.jobs_history_approval_request_expired),
    ApprovalEmailFailed(R.string.jobs_history_approval_email_failed),
    ApprovalRecorded(R.string.jobs_history_approval_recorded),
    WorkRecorded(R.string.jobs_history_work_recorded),
    WorkCorrected(R.string.jobs_history_work_corrected),
    JobCompleted(R.string.jobs_history_job_completed),
    JobDelivered(R.string.jobs_history_job_delivered),
    CustomerChanged(R.string.jobs_history_customer_changed),
    CustomerMessageRequested(R.string.jobs_history_customer_message_requested),
    ;

    companion object {
        private val byName: Map<String, JobEventKind> = entries.associateBy { it.name }

        fun fromRaw(raw: String?): JobEventKind? = raw?.let(byName::get)
    }
}

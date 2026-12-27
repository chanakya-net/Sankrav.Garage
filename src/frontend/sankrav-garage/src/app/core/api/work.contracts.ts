import type { DocumentCodeEmailStatus, DocumentVersionDto } from './documents.contracts';
import type { JobWorkStatus } from './jobs.contracts';

export type JobLineKind = 'Part' | 'Labour';
export type JobApprovalState = 'None' | 'WaitingForApproval' | 'CustomerDeclinedSome';
export type LineApprovalStatus = 'NotPriced' | 'NeedsApproval' | 'Covered' | 'Declined';
export type LineApprovalNeed =
  | 'None'
  | 'NewLine'
  | 'MoreQuantity'
  | 'HigherPrice'
  | 'ChangedAfterDecline'
  | 'UsedMoreThanApproved';
export type JobLineAttention = 'None' | 'UsedOnDeclined' | 'UsedWithoutApproval';
export type ApprovalDecision = 'Approved' | 'Declined' | 'PartlyApproved';
export type ApprovalLineDecision = 'Approved' | 'Declined';
export type ApprovalMethod = 'OnlineLink' | 'Phone' | 'InPerson' | 'Message';
export type ApprovalConcern = 'None' | 'SenderChangedContact' | 'StaffAddress';
export type ApprovalRequestStatus =
  | 'Sent'
  | 'Opened'
  | 'Approved'
  | 'Declined'
  | 'PartlyApproved'
  | 'Expired'
  | 'Replaced'
  | 'Cancelled'
  | 'Locked';
export type StaffAlertKind =
  | 'ApprovalAnswered'
  | 'ApprovalSentByMechanic'
  | 'ApprovalRequestExpired'
  | 'ApprovalRequestLocked'
  | 'AnswerFlagged'
  | 'ApprovalEmailFailed';
export type WorkEntryKind = 'Used' | 'Correction';

/** Amounts are whole paise. Quantities are exact decimal text such as "3.5"; never parse them into a float. */
export interface LineDecisionDto {
  readonly decision: ApprovalLineDecision;
  readonly quantity: string;
  readonly unitPricePaise: number | null;
  readonly customerNote: string | null;
  readonly customerComment: string | null;
  readonly method: ApprovalMethod;
  readonly estimateVersion: number | null;
  readonly at: string;
}

export interface WorkEntryDto {
  readonly id: string;
  readonly lineId: string;
  readonly quantity: string;
  readonly kind: WorkEntryKind;
  readonly reason: string | null;
  readonly onDeclinedLine: boolean;
  readonly memberId: string;
  readonly memberName: string;
  readonly createdAt: string;
}

export interface JobLineDto {
  readonly id: string;
  readonly kind: JobLineKind;
  readonly description: string;
  readonly reasonNeeded: string | null;
  readonly impactIfNotDone: string | null;
  readonly unit: string;
  readonly plannedQuantity: string;
  readonly unitPricePaise: number | null;
  readonly plannedTotalPaise: number | null;
  readonly isPriced: boolean;
  readonly usedQuantity: string;
  readonly status: LineApprovalStatus;
  readonly need: LineApprovalNeed;
  readonly attention: JobLineAttention;
  readonly decision: LineDecisionDto | null;
  readonly proposedBy: string;
  readonly proposedByName: string;
  readonly favouriteId: string | null;
  readonly entries: readonly WorkEntryDto[];
  readonly updatedAt: string;
}

export interface EstimateSummaryDto {
  readonly documentId: string;
  readonly version: number;
  readonly totalPaise: number | null;
  readonly needsApprovalPaise: number | null;
  readonly needsApprovalCount: number;
  readonly decision: ApprovalDecision | null;
  readonly createdAt: string;
  readonly createdByName: string;
  /** The lines this estimate asked the customer about (its needs-approval lines), as frozen with it. */
  readonly approvalLineIds: readonly string[];
}

export interface ApprovalRequestDto {
  readonly id: string;
  readonly documentId: string;
  readonly estimateVersion: number;
  readonly status: ApprovalRequestStatus;
  readonly recipientEmailMasked: string;
  readonly emailStatus: DocumentCodeEmailStatus;
  readonly sentAt: string;
  readonly expiresAt: string;
  readonly firstOpenedAt: string | null;
  readonly failedIdentityChecks: number;
  readonly sentBy: string;
  readonly sentByName: string;
  readonly senderChangedContact: boolean;
  readonly canResend: boolean;
  readonly canCancel: boolean;
}

export interface ApprovalLineDto {
  readonly jobLineId: string;
  readonly description: string;
  readonly decision: ApprovalLineDecision;
  readonly quantity: string;
  readonly unitPricePaise: number | null;
  readonly customerNote: string | null;
}

export interface ApprovalDto {
  readonly id: string;
  readonly documentId: string;
  readonly estimateVersion: number;
  readonly decision: ApprovalDecision;
  readonly method: ApprovalMethod;
  readonly approvedByName: string;
  readonly customerComment: string | null;
  readonly evidenceNote: string | null;
  readonly recipientEmailMasked: string | null;
  readonly concern: ApprovalConcern;
  readonly recordedByName: string | null;
  readonly at: string;
  readonly lines: readonly ApprovalLineDto[];
}

export interface HandoverDto {
  readonly completedAt: string | null;
  readonly deliveredAt: string | null;
  readonly externalBillNumber: string | null;
  readonly differenceReason: string | null;
  readonly latestCompletionDocumentId: string | null;
  readonly latestCompletionVersion: number | null;
  readonly completionTotalPaise: number | null;
}

export interface WorkPermissionsDto {
  readonly canEditLines: boolean;
  readonly canSeePrices: boolean;
  readonly canSetPrices: boolean;
  readonly canSendForApproval: boolean;
  readonly canRecordApproval: boolean;
  readonly canCompleteAndDeliver: boolean;
  readonly canEditCustomer: boolean;
}

export interface JobWorkDto {
  readonly jobId: string;
  readonly jobNumber: string;
  readonly revision: number;
  readonly workStatus: JobWorkStatus;
  readonly approvalState: JobApprovalState;
  readonly timeZone: string;
  readonly permissions: WorkPermissionsDto;
  readonly customerHasEmail: boolean;
  /** The approval link goes by WhatsApp first, so a customer without an email address can still get it. */
  readonly customerGetsWhatsApp: boolean;
  readonly customerPhoneUsable: boolean;
  readonly plannedTotalPaise: number | null;
  readonly approvedTotalPaise: number | null;
  readonly actualTotalPaise: number | null;
  readonly lines: readonly JobLineDto[];
  readonly estimates: readonly EstimateSummaryDto[];
  readonly openRequest: ApprovalRequestDto | null;
  readonly requests: readonly ApprovalRequestDto[];
  readonly approvals: readonly ApprovalDto[];
  readonly handover: HandoverDto;
}

export interface JobLineRequest {
  readonly expectedRevision: number;
  readonly kind: JobLineKind;
  readonly description: string;
  readonly reasonNeeded: string | null;
  readonly impactIfNotDone: string | null;
  readonly unit: string;
  readonly quantity: string;
  readonly unitPricePaise?: number | null;
  readonly favouriteId?: string | null;
}

export interface WorkEntryRequest {
  readonly entryId: string;
  readonly quantity: string;
  readonly kind?: WorkEntryKind;
  readonly reason?: string | null;
  readonly confirmDeclined?: boolean;
}

export interface WorkDocumentResult {
  readonly document: DocumentVersionDto;
  readonly replayed: boolean;
  readonly work: JobWorkDto;
}

export interface StaffItemDecision {
  readonly jobLineId: string;
  readonly decision: ApprovalLineDecision;
  readonly note: string | null;
}

export interface RecordApprovalRequest {
  readonly approvedByName: string;
  readonly method: Exclude<ApprovalMethod, 'OnlineLink'>;
  readonly evidenceNote: string | null;
  readonly items: readonly StaffItemDecision[];
}

export interface FavouriteDto {
  readonly id: string;
  readonly kind: JobLineKind;
  readonly description: string;
  readonly reasonNeeded: string | null;
  readonly impactIfNotDone: string | null;
  readonly unit: string;
  readonly unitPricePaise: number | null;
}

export interface FavouriteRequest {
  readonly kind: JobLineKind;
  readonly description: string;
  readonly reasonNeeded: string | null;
  readonly impactIfNotDone: string | null;
  readonly unit: string;
  readonly unitPricePaise: number;
}

export interface WorkSettingsDto {
  readonly approvalLinkDays: number;
  readonly hidePricesFromMechanics: boolean;
}

export interface StaffAlertDto {
  readonly id: string;
  readonly jobId: string;
  readonly jobNumber: string;
  readonly registration: string;
  readonly kind: StaffAlertKind;
  readonly approvedCount: number | null;
  readonly declinedCount: number | null;
  readonly customerComment: string | null;
  readonly estimateVersion: number | null;
  readonly createdAt: string;
  readonly readAt: string | null;
}

export interface StaffAlertsDto {
  readonly unreadCount: number;
  readonly alerts: readonly StaffAlertDto[];
}

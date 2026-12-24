import type { WorkshopRole } from './garage.contracts';

export type JobWorkStatus = 'Draft' | 'Open' | 'InProgress' | 'WorkComplete' | 'Delivered' | 'Cancelled';
export type JobDelayReason = 'None' | 'WaitingForApproval' | 'WaitingForParts';
export type JobMode = 'Standalone';
export type JobEventKind =
  | 'Opened'
  | 'IntakeChanged'
  | 'StatusChanged'
  | 'DelayReasonChanged'
  | 'AssignmentChanged'
  | 'NoteAdded'
  | 'PhotoAdded'
  | 'PhotoRemoved'
  | 'DocumentLinkShared'
  | 'DocumentCodeEmailed'
  | 'DocumentCodeEmailFailed'
  | 'DocumentCodeResent'
  | 'DocumentOpenedByCustomer'
  | 'DocumentLinkLocked'
  | 'DocumentLinkExpired'
  | 'DocumentLinkDeletedAfterDelivery'
  | 'DocumentLinkRevoked'
  | 'LineAdded'
  | 'LineChanged'
  | 'LineRemoved'
  | 'EstimateCreated'
  | 'ApprovalRequestSent'
  | 'ApprovalRequestResent'
  | 'ApprovalRequestCancelled'
  | 'ApprovalRequestReplaced'
  | 'ApprovalRequestOpened'
  | 'ApprovalRequestLocked'
  | 'ApprovalRequestExpired'
  | 'ApprovalEmailFailed'
  | 'ApprovalRecorded'
  | 'WorkRecorded'
  | 'WorkCorrected'
  | 'JobCompleted'
  | 'JobDelivered'
  | 'CustomerChanged'
  | 'CustomerMessageRequested';

/** Every JobEventKind the server sends, in its own order (Domain/Enums/JobEnums.cs). */
export const JOB_EVENT_KINDS: readonly JobEventKind[] = [
  'Opened',
  'IntakeChanged',
  'StatusChanged',
  'DelayReasonChanged',
  'AssignmentChanged',
  'NoteAdded',
  'PhotoAdded',
  'PhotoRemoved',
  'DocumentLinkShared',
  'DocumentCodeEmailed',
  'DocumentCodeEmailFailed',
  'DocumentCodeResent',
  'DocumentOpenedByCustomer',
  'DocumentLinkLocked',
  'DocumentLinkExpired',
  'DocumentLinkDeletedAfterDelivery',
  'DocumentLinkRevoked',
  'LineAdded',
  'LineChanged',
  'LineRemoved',
  'EstimateCreated',
  'ApprovalRequestSent',
  'ApprovalRequestResent',
  'ApprovalRequestCancelled',
  'ApprovalRequestReplaced',
  'ApprovalRequestOpened',
  'ApprovalRequestLocked',
  'ApprovalRequestExpired',
  'ApprovalEmailFailed',
  'ApprovalRecorded',
  'WorkRecorded',
  'WorkCorrected',
  'JobCompleted',
  'JobDelivered',
  'CustomerChanged',
  'CustomerMessageRequested',
];

export const JOB_WORK_STATUSES: readonly JobWorkStatus[] = [
  'Draft',
  'Open',
  'InProgress',
  'WorkComplete',
  'Delivered',
  'Cancelled',
];
export const ACTIVE_JOB_STATUSES: readonly JobWorkStatus[] = ['Open', 'InProgress', 'WorkComplete'];
export const JOB_DELAY_REASONS: readonly JobDelayReason[] = ['None', 'WaitingForApproval', 'WaitingForParts'];
/** Fuel gauge steps: 0 = empty, 8 = full. */
export const FUEL_LEVEL_MAX = 8;

export interface VehicleDto {
  readonly id: string;
  readonly customerId: string;
  readonly registrationNumber: string;
  readonly makeModel: string | null;
  readonly lastOdometerKm: number | null;
}

export interface CustomerDto {
  readonly id: string;
  readonly name: string;
  readonly phone: string;
  readonly email: string | null;
  /** The answer about WhatsApp messages. Null, or missing in older saved data, means never asked. */
  readonly messagesAllowed?: boolean | null;
  readonly createdAt: string;
  readonly vehicles: readonly VehicleDto[];
}

export interface JobIntakeDto {
  readonly odometerKm: number | null;
  /** 0..8 nine gauge steps, 0 = empty, 8 = full. */
  readonly fuelLevel: number | null;
  readonly complaint: string | null;
  readonly requestedWork: string | null;
  readonly belongings: string | null;
  readonly existingDamage: string | null;
  readonly roughEstimatePaise?: number | null;
}

export interface JobAssigneeDto {
  readonly memberId: string;
  readonly displayName: string;
  readonly role: WorkshopRole;
}

export interface JobNoteDto {
  readonly id: string;
  readonly body: string;
  readonly memberId: string;
  readonly authorName: string;
  readonly createdAt: string;
}

export interface JobSummaryDto {
  readonly id: string;
  readonly jobNumber: string;
  readonly mode: JobMode;
  readonly workStatus: JobWorkStatus;
  readonly delayReason: JobDelayReason;
  readonly revision: number;
  readonly customerName: string;
  readonly customerPhone: string;
  readonly registrationNumber: string;
  readonly makeModel: string | null;
  readonly openedAt: string;
  /** yyyy-MM-dd */
  readonly expectedHandover: string | null;
  readonly assignee: JobAssigneeDto | null;
  readonly isAgeing: boolean;
  readonly daysOpen: number;
}

export interface JobBookDto {
  /** IANA zone of the workshop. */
  readonly timeZone: string;
  readonly ageingAfterDays: number;
  readonly jobs: readonly JobSummaryDto[];
}

export interface JobDetailDto {
  readonly id: string;
  readonly jobNumber: string;
  readonly mode: JobMode;
  readonly workStatus: JobWorkStatus;
  readonly delayReason: JobDelayReason;
  readonly revision: number;
  readonly customerId: string;
  readonly vehicleId: string;
  /** Customer name as at intake. */
  readonly customerName: string;
  readonly customerPhone: string;
  readonly customerEmail: string | null;
  readonly registrationNumber: string;
  readonly makeModel: string | null;
  readonly openedAt: string;
  readonly updatedAt: string;
  readonly expectedHandover: string | null;
  readonly timeZone: string;
  readonly intake: JobIntakeDto;
  readonly assignee: JobAssigneeDto | null;
  readonly previousOdometerKm: number | null;
  readonly notes: readonly JobNoteDto[];
  /** Status moves the caller may make now. */
  readonly allowedStatuses: readonly JobWorkStatus[];
}

export interface JobFieldChangeDto {
  readonly field: string;
  readonly from: string | null;
  readonly to: string | null;
}

export interface JobEventDto {
  readonly id: string;
  readonly kind: JobEventKind;
  readonly changes: readonly JobFieldChangeDto[];
  readonly memberId: string | null;
  readonly memberName: string | null;
  readonly at: string;
}

export interface CreateCustomerRequest {
  readonly name: string;
  readonly phone: string;
  readonly email?: string | null;
  /** The server accepts a request without it, but a saved form always records an answer. */
  readonly messagesAllowed: boolean;
}

export interface CreateVehicleRequest {
  readonly customerId: string;
  readonly registrationNumber: string;
  readonly makeModel?: string | null;
}

export interface OpenJobRequest {
  /** Made on the phone once per draft and reused on every retry. */
  readonly requestKey: string;
  readonly customerId: string;
  readonly vehicleId: string;
  readonly intake: JobIntakeDto;
  readonly expectedHandover?: string | null;
  readonly assigneeMemberId?: string | null;
}

export interface JobBookQuery {
  readonly statuses?: readonly JobWorkStatus[];
  readonly assigned?: 'me' | 'none' | string;
  readonly search?: string;
}

export interface UpdateIntakeRequest {
  readonly expectedRevision: number;
  readonly intake: JobIntakeDto;
  readonly expectedHandover: string | null;
}

export interface ChangeStatusRequest {
  readonly expectedRevision: number;
  readonly status: JobWorkStatus;
  /** Omit (or null) to keep the job's current delay reason; 'None' clears it. */
  readonly delayReason?: JobDelayReason | null;
}

export interface ChangeAssignmentRequest {
  readonly expectedRevision: number;
  readonly memberId: string | null;
}

export interface AddNoteRequest {
  /** Made on the phone once per note and reused on retry. */
  readonly noteId: string;
  readonly body: string;
}

/** Body of a 409 Job.RevisionConflict reply. */
export interface JobRevisionConflictProblem {
  readonly status?: number;
  readonly code?: string;
  readonly current?: JobDetailDto;
}

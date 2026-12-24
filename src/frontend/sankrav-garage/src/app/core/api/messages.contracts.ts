export type JobMessageKind = 'JobReceived';
export type JobMessageStatus = 'Waiting' | 'Queued' | 'Sent' | 'Delivered' | 'Read' | 'Failed' | 'Unconfirmed';
export type JobMessageBlock =
  | 'Off' | 'JobClosed' | 'PhoneNotIndian' | 'ConsentDeclined' | 'ConsentMissing' | 'TemplateUnavailable' | 'AlreadySent';

export interface JobMessageDto {
  readonly id: string;
  readonly kind: JobMessageKind;
  readonly status: JobMessageStatus;
  /** A short code for a failure, never provider text. */
  readonly outcome: string | null;
  readonly recipientPhone: string;
  readonly requestedByName: string;
  readonly requestedAt: string;
  readonly updatedAt: string;
}

export interface JobMessageOptionDto {
  readonly kind: JobMessageKind;
  /** Null when the button may be pressed. */
  readonly blocked: JobMessageBlock | null;
}

export interface JobMessagesDto {
  readonly enabled: boolean;
  /** Where the next message would go; null when the customer's number cannot get one. */
  readonly recipientPhone: string | null;
  /** Stands for that number. The request returns it, so a number changed in between is noticed. */
  readonly recipientKey: string | null;
  readonly options: readonly JobMessageOptionDto[];
  readonly messages: readonly JobMessageDto[];
}

export interface SendJobMessageRequest {
  /** Made once per press and reused on retry, so a lost reply never sends the message twice. */
  readonly messageId: string;
  readonly kind: JobMessageKind;
  readonly recipientKey: string;
}

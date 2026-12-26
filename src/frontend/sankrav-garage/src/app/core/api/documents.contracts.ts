import type { PhotoKind } from '../photos/photo-evidence';

export type DocumentKind = 'Intake' | 'Estimate' | 'Completion';
export type DocumentCodeEmailStatus = 'Queued' | 'Sent' | 'Failed';
export type DocumentLinkEndReason = 'Expired' | 'Delivered' | 'Revoked';
export type DocumentShareChannel = 'share' | 'copy';

export interface WorkshopDocumentSettingsDto {
  readonly linkDefaultDays: number;
  readonly deleteAfterDeliveryDefault: boolean;
  readonly deleteAfterDeliveryDays: number;
}

export interface WorkshopReceiptSnapshotDto {
  readonly name: string;
  readonly phone: string;
  readonly address: string;
  readonly timeZone: string;
}

export interface DocumentPhotoSnapshotDto {
  readonly sourcePhotoId: string;
  readonly kind: PhotoKind;
  readonly takenAt: string;
  readonly width: number;
  readonly height: number;
}

export interface IntakeReceiptContentDto {
  readonly workshop: WorkshopReceiptSnapshotDto;
  readonly jobNumber: string;
  readonly jobOpenedAt: string;
  readonly expectedHandover: string | null;
  readonly customerName: string;
  readonly customerPhone: string;
  readonly vehicleRegistration: string;
  readonly vehicleMakeModel: string | null;
  readonly odometerKm: number | null;
  readonly fuelLevel: number | null;
  readonly complaint: string | null;
  readonly requestedWork: string | null;
  readonly belongings: string | null;
  readonly existingDamage: string | null;
  readonly roughEstimatePaise?: number | null;
  readonly photos: readonly DocumentPhotoSnapshotDto[];
}

export interface DocumentPreviewPhotoDto {
  readonly sourcePhotoId: string;
  readonly kind: PhotoKind;
  readonly takenAt: string;
  readonly width: number;
  readonly height: number;
  readonly url: string;
}

export interface DocumentPreviewDto {
  readonly kind: DocumentKind;
  readonly jobRevision: number;
  readonly schemaVersion: number;
  readonly language: string;
  readonly content: IntakeReceiptContentDto;
  readonly photos: readonly DocumentPreviewPhotoDto[];
}

export interface DocumentLinkDto {
  readonly id: string;
  readonly documentId: string;
  readonly recipientEmailMasked: string;
  readonly codeEmailStatus: DocumentCodeEmailStatus;
  readonly codeSentAt: string | null;
  readonly isLocked: boolean;
  readonly lockedUntilResend: boolean;
  readonly lockedUntil: string | null;
  readonly expiresAt: string;
  readonly deleteAfterDeliveryDays: number | null;
  readonly endsAt: string;
  readonly revokedAt: string | null;
  readonly endedAt: string | null;
  readonly endReason: DocumentLinkEndReason | null;
  readonly createdAt: string;
  readonly createdByName: string;
}

export interface DocumentVersionDto {
  readonly id: string;
  readonly jobId: string;
  readonly kind: DocumentKind;
  readonly version: number;
  readonly schemaVersion: number;
  readonly language: string;
  /** Intake receipts only. Estimates and completion summaries carry their own content below. */
  readonly content: IntakeReceiptContentDto | null;
  /** Left out for mechanics when the owner hides prices. */
  readonly estimate?: { readonly jobNumber: string } | null;
  readonly completion?: { readonly jobNumber: string } | null;
  readonly photoCount: number;
  readonly pdfReady: boolean;
  readonly createdAt: string;
  readonly createdByName: string;
  readonly links: readonly DocumentLinkDto[];
}

export interface JobDocumentsDto {
  readonly jobId: string;
  readonly defaultLanguage: string;
  readonly linkDefaults: WorkshopDocumentSettingsDto;
  readonly versions: readonly DocumentVersionDto[];
}

export interface PreviewDocumentRequest {
  readonly kind: DocumentKind;
  readonly expectedRevision?: number;
  readonly language?: string;
  readonly photoIds: readonly string[];
}

export interface CreateDocumentRequest {
  readonly kind: DocumentKind;
  readonly expectedRevision: number;
  readonly requestKey: string;
  readonly language?: string;
  readonly photoIds: readonly string[];
}

export interface CreateDocumentLinkRequest {
  /** Null when there is no email: the access code can then only go by WhatsApp. */
  readonly recipientEmail: string | null;
  readonly expiresInDays: number;
  readonly deleteAfterDeliveryDays: number | null;
  readonly saveEmailToCustomer?: boolean;
}

export interface CreatedDocumentLinkDto {
  readonly id: string;
  readonly documentId: string;
  readonly url: string;
  readonly recipientEmailMasked: string;
  readonly codeEmailStatus: DocumentCodeEmailStatus;
  readonly expiresAt: string;
  readonly deleteAfterDeliveryDays: number | null;
  readonly endsAt: string;
  readonly createdAt: string;
  /** The customer also gets the link by WhatsApp, so staff need not share it. */
  readonly linkSentByWhatsApp?: boolean;
}

export interface ResendAccessCodeResultDto {
  readonly linkId: string;
  readonly recipientEmailMasked: string;
  readonly codeEmailStatus: DocumentCodeEmailStatus;
}

/** A code sent by WhatsApp shows a masked phone number where an emailed one shows a masked address. */
export function isSentByWhatsApp(link: { readonly recipientEmailMasked: string }): boolean {
  return !link.recipientEmailMasked.includes('@');
}

import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideDownload,
  LucideEye,
  LucideFileText,
  LucideMail,
  LucideRefreshCw,
  LucideShare2,
  LucideTrash2,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbConfirmService,
  IbErrorBannerComponent,
  IbSelectComponent,
  type IbSelectOption,
  IbTagComponent,
} from '@sankrav.garage/ui';
import {
  type CreateDocumentLinkRequest,
  type CreatedDocumentLinkDto,
  type DocumentLinkDto,
  type DocumentVersionDto,
  isSentByWhatsApp,
} from '../../../core/api/documents.contracts';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import { AuthService } from '../../../core/auth/auth.service';
import { NATIVE_LANGUAGE_NAMES, SUPPORTED_LANGUAGES } from '../../../core/i18n/language.constants';
import { formatRupees } from '../../../core/money/money';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopShort, formatWorkshopTime } from '../../../core/jobs/job-presentation';
import { JobDetailStore } from './job-detail.store';
import { JobDocumentSharePanelComponent } from './job-document-share-panel.component';
import { JobDocumentsStore } from './job-documents.store';

@Component({
  selector: 'app-job-documents',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    IbSelectComponent,
    IbTagComponent,
    JobDocumentSharePanelComponent,
    LucideDownload,
    LucideEye,
    LucideFileText,
    LucideMail,
    LucideRefreshCw,
    LucideShare2,
    LucideTrash2,
  ],
  templateUrl: './job-documents.component.html',
  providers: [JobDocumentsStore],
})
export class JobDocumentsComponent {
  protected readonly store = inject(JobDocumentsStore);
  private readonly destroy = inject(DestroyRef);
  private readonly auth = inject(AuthService);
  protected readonly firstReceipt = computed(() =>
    this.afterIntake() && !this.store.versions().some((version) => version.kind === 'Intake'),
  );
  private readonly jobDetail = inject(JobDetailStore);
  private readonly localization = inject(LocalizationService);
  private readonly transloco = inject(TranslocoService);
  private readonly confirm = inject(IbConfirmService);

  protected readonly rupees = formatRupees;
  readonly job = input.required<JobDetailDto>();
  readonly afterIntake = input(false);
  readonly receiptSaved = output<void>();
  protected readonly quickShare = signal<string | null>(null);
  readonly waitingPhotos = input(0);
  readonly canShare = input<boolean>(false);

  protected readonly shareDisabled = computed(() =>
    this.store.busy() || this.store.loading() || this.waitingPhotos() > 0 || !this.store.jobId() || !!this.store.errorMessage(),
  );
  protected readonly canCreate = computed(() => this.canShare() && this.job().workStatus !== 'WorkComplete');
  protected readonly canSaveEmailToCustomer = computed(() => this.jobDetail.canEditCustomer());
  protected readonly languageOptions = computed<readonly IbSelectOption<string>[]>(() =>
    SUPPORTED_LANGUAGES.map((code) => ({ value: code, label: NATIVE_LANGUAGE_NAMES[code] })),
  );

  /** The job whose receipt was already sent by itself. After a failure, staff try again with the button. */
  private sentForJob: string | null = null;

  private readonly loadId = computed(() => this.afterIntake() && this.waitingPhotos() > 0 ? null : this.job().id);

  constructor() {
    effect(() => {
      const id = this.loadId();
      if (id) untracked(() => this.store.load(id));
    });
    effect(() => {
      const id = this.job().id;
      const ready = this.firstReceipt() && this.canCreate() && !this.shareDisabled() && this.store.jobId() === id;
      if (!ready || this.sentForJob === id) return;
      this.sentForJob = id;
      untracked(() => void this.saveReceipt(true, true));
    });
  }

  protected closeShare(): void {
    this.quickShare.set(null);
    this.store.closeSharePanel();
  }

  protected isPhotoSelected(photoId: string): boolean {
    return this.store.selectedPhotoIds().includes(photoId);
  }

  protected timeLabel(value: string): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.job().timeZone);
  }

  protected shortDateLabel(value: string): string {
    return formatWorkshopShort(value, this.localization.currentLanguage(), this.job().timeZone);
  }

  protected codeStatusKey(link: DocumentLinkDto): string {
    return `documents.${isSentByWhatsApp(link) ? 'whatsAppStatus' : 'emailStatus'}.${link.codeEmailStatus}`;
  }

  protected linkStatusKey(link: DocumentLinkDto): string {
    if (link.endReason === 'Revoked' || link.revokedAt) {
      return 'documents.linkStatus.revoked';
    }
    if (link.endReason === 'Delivered') {
      return 'documents.linkStatus.deletedAfterDelivery';
    }
    if (link.endReason === 'Expired' || link.endedAt || this.isPastDue(link)) {
      const endsAtMs = Date.parse(link.endsAt);
      const expiresAtMs = Date.parse(link.expiresAt);
      if (link.deleteAfterDeliveryDays !== null && Number.isFinite(endsAtMs) && Number.isFinite(expiresAtMs) && endsAtMs < expiresAtMs) {
        return 'documents.linkStatus.deletedAfterDelivery';
      }
      return 'documents.linkStatus.expired';
    }
    if (link.isLocked) {
      return 'documents.linkStatus.locked';
    }
    return 'documents.linkStatus.active';
  }

  protected linkStatusTone(link: DocumentLinkDto): 'neutral' | 'success' | 'warn' | 'danger' {
    if (!this.isLinkLive(link)) {
      return 'neutral';
    }
    return link.isLocked ? 'warn' : 'success';
  }

  protected isLinkLive(link: DocumentLinkDto): boolean {
    return !link.endedAt && !link.revokedAt && !link.endReason && !this.isPastDue(link);
  }

  private isPastDue(link: DocumentLinkDto): boolean {
    const endsAtMs = Date.parse(link.endsAt);
    return Number.isFinite(endsAtMs) && endsAtMs <= Date.now();
  }

  protected async previewReceipt(): Promise<void> {
    if (!this.canCreate()) return;
    await this.store.requestPreview(this.job().revision);
  }

  /** With `automatic`, nobody pressed anything, so the phone's share sheet must not open by itself. */
  protected async saveReceipt(share = false, automatic = false): Promise<void> {
    if (!this.canCreate() || (share && this.shareDisabled())) return;
    const job = this.job();
    const member = this.auth.activeWorkshop()?.memberId;
    const current = () => !this.destroy.destroyed && this.job().id === job.id && this.auth.activeWorkshop()?.memberId === member;
    const version = await this.store.createVersion(job.revision, () => this.jobDetail.reload());
    if (!version || !current() || version.jobId !== job.id || version.kind !== 'Intake') return;
    this.receiptSaved.emit();
    if (share) await this.shareReceipt(version, job.customerEmail?.trim() ?? '', current, automatic);
  }

  private async shareReceipt(
    version: DocumentVersionDto,
    email: string,
    current: () => boolean,
    automatic: boolean,
  ): Promise<void> {
    this.quickShare.set(version.id);
    this.store.openSharePanel(version);
    // The customer was edited in the meantime: staff choose the address themselves.
    if (email !== (this.job().customerEmail?.trim() ?? '')) return;
    const link = await this.createReceiptLink(version.id, email || null, current);
    if (link && !link.linkSentByWhatsApp && !automatic) await this.openShareSheet(link, current);
  }

  private async createReceiptLink(
    documentId: string,
    email: string | null,
    current: () => boolean,
  ): Promise<CreatedDocumentLinkDto | null> {
    const defaults = this.store.linkDefaults();
    const link = await this.store.createLink(documentId, {
      recipientEmail: email,
      expiresInDays: defaults.linkDefaultDays,
      deleteAfterDeliveryDays: defaults.deleteAfterDeliveryDefault ? defaults.deleteAfterDeliveryDays : null,
      saveEmailToCustomer: false,
    }, () => this.jobDetail.reload());
    return current() && link?.documentId === documentId && this.store.createdLink()?.id === link.id ? link : null;
  }

  private async openShareSheet(link: CreatedDocumentLinkDto, current: () => boolean): Promise<void> {
    if (!navigator.share || document.hidden) return;
    try {
      await navigator.share({ url: link.url });
      if (current()) await this.store.recordLinkShared({ linkId: link.id, channel: 'share' });
    } catch {
      // Cancellation or expired user activation leaves Share and Copy available in the open panel.
    }
  }

  protected async createLink(version: DocumentVersionDto, request: CreateDocumentLinkRequest): Promise<void> {
    await this.store.createLink(version.id, request, () => this.jobDetail.reload());
  }

  protected async confirmRevoke(link: DocumentLinkDto): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: this.transloco.translate('documents.revokeTitle'),
      message: this.transloco.translate('documents.revokeWarning'),
      confirmLabel: this.transloco.translate('documents.revokeConfirm'),
      cancelLabel: this.transloco.translate('intake.cancel'),
      tone: 'danger',
      closeLabel: this.transloco.translate('app.close'),
    });
    if (confirmed) {
      await this.store.revokeLink(link.id);
    }
  }
}

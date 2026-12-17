import { ChangeDetectionStrategy, Component, computed, effect, inject, input, untracked } from '@angular/core';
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
import type { CreateDocumentLinkRequest, DocumentLinkDto, DocumentVersionDto } from '../../../core/api/documents.contracts';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import { NATIVE_LANGUAGE_NAMES, SUPPORTED_LANGUAGES } from '../../../core/i18n/language.constants';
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
  private readonly jobDetail = inject(JobDetailStore);
  private readonly localization = inject(LocalizationService);
  private readonly transloco = inject(TranslocoService);
  private readonly confirm = inject(IbConfirmService);

  readonly job = input.required<JobDetailDto>();
  readonly canShare = input<boolean>(false);

  protected readonly canCreate = computed(() => this.canShare() && this.job().workStatus !== 'WorkComplete');
  protected readonly canSaveEmailToCustomer = computed(() => this.jobDetail.canEditCustomer());
  protected readonly languageOptions = computed<readonly IbSelectOption<string>[]>(() =>
    SUPPORTED_LANGUAGES.map((code) => ({ value: code, label: NATIVE_LANGUAGE_NAMES[code] })),
  );

  constructor() {
    effect(() => {
      const id = this.job().id;
      untracked(() => this.store.load(id));
    });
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

  protected async saveReceipt(): Promise<void> {
    if (!this.canCreate()) return;
    await this.store.createVersion(this.job().revision, () => this.jobDetail.reload());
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

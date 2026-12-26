import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import {
  type AbstractControl,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  type ValidationErrors,
  Validators,
} from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideCheck, LucideCopy, LucideShare2 } from '@lucide/angular';
import { IbButtonDirective, IbToastService } from '@sankrav.garage/ui';
import {
  type CreateDocumentLinkRequest,
  type CreatedDocumentLinkDto,
  type DocumentShareChannel,
  type DocumentVersionDto,
  type WorkshopDocumentSettingsDto,
  isSentByWhatsApp,
} from '../../../core/api/documents.contracts';

export interface LinkSharedEvent {
  readonly linkId: string;
  readonly channel: DocumentShareChannel;
}

const MIN_DAYS = 1;
const MAX_DAYS = 60;
const EMAIL_RULES = [Validators.email, Validators.maxLength(254)];

function wholeNumber(control: AbstractControl<number | null>): ValidationErrors | null {
  return control.value === null || Number.isInteger(control.value) ? null : { integer: true };
}

/** Form for creating a link on one frozen document version and sharing ONLY the link via phone share sheet or copy. */
@Component({
  selector: 'app-job-document-share-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, IbButtonDirective, LucideCheck, LucideCopy, LucideShare2],
  templateUrl: './job-document-share-panel.component.html',
})
export class JobDocumentSharePanelComponent {
  private readonly transloco = inject(TranslocoService);
  private readonly toast = inject(IbToastService);

  readonly version = input.required<DocumentVersionDto>();
  readonly customerEmail = input<string | null>(null);
  /** False once the customer is locked (Work complete): sharing must never change the customer's saved email. */
  readonly canSaveEmailToCustomer = input<boolean>(false);
  readonly defaults = input.required<WorkshopDocumentSettingsDto>();
  readonly busy = input<boolean>(false);
  readonly createdLink = input<CreatedDocumentLinkDto | null>(null);

  readonly createRequested = output<CreateDocumentLinkRequest>();
  readonly shared = output<LinkSharedEvent>();
  readonly closed = output<void>();

  protected readonly copied = signal(false);
  protected readonly canNativeShare = typeof navigator !== 'undefined' && typeof navigator.share === 'function';
  protected readonly maxDays = MAX_DAYS;

  protected readonly form = new FormGroup({
    recipientEmail: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, ...EMAIL_RULES],
    }),
    saveEmailToCustomer: new FormControl<boolean>(true, { nonNullable: true }),
    expiresInDays: new FormControl<number | null>(30, [
      Validators.required,
      wholeNumber,
      Validators.min(MIN_DAYS),
      Validators.max(MAX_DAYS),
    ]),
    deleteAfterDelivery: new FormControl<boolean>(true, { nonNullable: true }),
    deleteAfterDeliveryDays: new FormControl<number | null>(7, [
      wholeNumber,
      Validators.min(MIN_DAYS),
      Validators.max(MAX_DAYS),
    ]),
  });

  /** How this link's code reaches the customer, or for a new link, how it can. */
  protected readonly noticeKey = computed(() => {
    const link = this.createdLink();
    if (!link) return this.canUseWhatsApp() ? 'documents.codeByWhatsAppOrEmail' : 'documents.accessCodeNotice';
    if (link.linkSentByWhatsApp) return 'documents.linkAndCodeByWhatsApp';
    return isSentByWhatsApp(link) ? 'documents.codeByWhatsApp' : 'documents.accessCodeNotice';
  });
  /** The approved WhatsApp wording names the vehicle intake, so other documents need an email. */
  private readonly canUseWhatsApp = computed(() => this.version().kind === 'Intake');

  constructor() {
    effect(() => {
      const email = this.customerEmail() ?? '';
      const defs = this.defaults();
      const canSave = this.canSaveEmailToCustomer();
      const emailRules = this.canUseWhatsApp() ? EMAIL_RULES : [Validators.required, ...EMAIL_RULES];
      this.version();
      untracked(() => {
        this.form.controls.recipientEmail.setValidators(emailRules);
        this.copied.set(false);
        this.form.reset({
          recipientEmail: email,
          saveEmailToCustomer: canSave,
          expiresInDays: defs.linkDefaultDays,
          deleteAfterDelivery: defs.deleteAfterDeliveryDefault,
          deleteAfterDeliveryDays: defs.deleteAfterDeliveryDays,
        });
      });
    });
  }

  protected showsSaveEmailToggle(): boolean {
    if (!this.canSaveEmailToCustomer()) {
      return false;
    }
    const typed = this.form.controls.recipientEmail.value.trim().toLowerCase();
    const saved = (this.customerEmail() ?? '').trim().toLowerCase();
    return typed.length > 0 && typed !== saved;
  }

  protected submit(): void {
    const deleteOn = this.form.controls.deleteAfterDelivery.value;
    const deliveryDays = this.form.controls.deleteAfterDeliveryDays.value;
    if (
      this.form.controls.recipientEmail.invalid ||
      this.form.controls.expiresInDays.invalid ||
      (deleteOn && (deliveryDays === null || this.form.controls.deleteAfterDeliveryDays.invalid))
    ) {
      this.form.markAllAsTouched();
      return;
    }
    const { recipientEmail, saveEmailToCustomer, expiresInDays } = this.form.getRawValue();
    if (expiresInDays === null) {
      return;
    }
    this.createRequested.emit({
      recipientEmail: recipientEmail.trim(),
      expiresInDays,
      deleteAfterDeliveryDays: deleteOn ? deliveryDays : null,
      saveEmailToCustomer: this.showsSaveEmailToggle() ? saveEmailToCustomer : false,
    });
  }

  protected async shareNative(link: CreatedDocumentLinkDto): Promise<void> {
    if (!this.canNativeShare) {
      await this.copyLink(link);
      return;
    }
    try {
      await navigator.share({
        title: this.transloco.translate(`documents.kindTitle.${this.version().kind}`),
        url: link.url,
      });
      this.shared.emit({ linkId: link.id, channel: 'share' });
    } catch (err: unknown) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        return;
      }
      await this.copyLink(link);
    }
  }

  protected async copyLink(link: CreatedDocumentLinkDto): Promise<void> {
    try {
      await navigator.clipboard.writeText(link.url);
      this.copied.set(true);
      this.toast.show('success', this.transloco.translate('documents.linkCopied'));
      this.shared.emit({ linkId: link.id, channel: 'copy' });
    } catch {
      this.toast.show('danger', this.transloco.translate('documents.copyFailed'));
    }
  }
}

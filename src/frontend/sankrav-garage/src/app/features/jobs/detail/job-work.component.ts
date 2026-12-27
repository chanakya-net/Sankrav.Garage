import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideClipboardPlus, LucidePencil, LucideTrash2 } from '@lucide/angular';
import { IbButtonDirective, IbConfirmService, IbErrorBannerComponent, IbTagComponent, type IbTagTone } from '@sankrav.garage/ui';
import type { JobLineDto, JobWorkDto, LineApprovalStatus } from '../../../core/api/work.contracts';
import { formatRupees, isValidCorrection, isValidQuantity } from '../../../core/money/money';
import { JobLineFormComponent } from './job-line-form.component';
import { JobWorkApprovalsComponent } from './job-work-approvals.component';
import { JobWorkHandoverComponent } from './job-work-handover.component';
import { type LineDraft, JobWorkStore } from './job-work.store';

/** The same bounds as WorkEntry.ReasonMinLength/ReasonMaxLength on the server; the minimum applies to corrections. */
export const USED_REASON_MIN = 3;
export const USED_REASON_MAX = 300;

const STATUS_TONES: Record<LineApprovalStatus, IbTagTone> = {
  NotPriced: 'neutral',
  NeedsApproval: 'warn',
  Covered: 'success',
  Declined: 'danger',
};

/**
 * The Work tab: what the job needs, what the customer agreed to, what was used, and the handover.
 * Mechanics add lines and record what they used; prices stay hidden from them when the owner says so.
 */
@Component({
  selector: 'app-job-work',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    IbTagComponent,
    LucideClipboardPlus,
    LucidePencil,
    LucideTrash2,
    JobLineFormComponent,
    JobWorkApprovalsComponent,
    JobWorkHandoverComponent,
  ],
  templateUrl: './job-work.component.html',
  providers: [JobWorkStore],
})
export class JobWorkComponent {
  protected readonly store = inject(JobWorkStore);
  private readonly confirmService = inject(IbConfirmService);
  private readonly transloco = inject(TranslocoService);

  readonly jobId = input.required<string>();
  /** The job revision the page shows; when it moves past the tab's copy, the tab reloads. */
  readonly jobRevision = input<number>(0);
  /** A write here moved the job on; the page reloads so its own edits use the new revision. */
  readonly changed = output<JobWorkDto>();

  /** 'new', a line id being edited, or null. */
  protected readonly editing = signal<string | null>(null);
  private readonly editFormHost = viewChild<ElementRef<HTMLElement>>('editFormHost');
  /** The line whose "record used" box is open. */
  protected readonly usingLine = signal<string | null>(null);
  protected readonly usedQuantity = signal('');
  protected readonly usedReason = signal('');
  protected readonly correction = signal(false);
  /**
   * Kept until the server answers, so a repeated tap records the use once. It belongs to the inputs it was first
   * sent with: once the quantity, kind or reason changes, a new one is made, so the server never sees a reused ID with
   * a different body.
   */
  private entryId: string | null = null;
  private entryInputs: string | null = null;
  protected readonly usedReasonMax = USED_REASON_MAX;

  protected readonly editingLine = computed(() => this.store.lines().find((l) => l.id === this.editing()) ?? null);
  protected readonly canEdit = computed(() => !this.store.workComplete() && !!this.store.permissions()?.canEditLines);
  protected readonly formatRupees = formatRupees;

  constructor() {
    // Nothing being edited or recorded for one job carries over to the next one opened in the same tab.
    effect(() => {
      this.jobId();
      this.store.workComplete();
      untracked(() => {
        this.editing.set(null);
        this.usingLine.set(null);
        this.usedQuantity.set('');
        this.usedReason.set('');
        this.correction.set(false);
        this.entryId = null;
        this.entryInputs = null;
      });
    });
    effect(() => {
      const jobId = this.jobId();
      const revision = this.jobRevision();
      const work = untracked(() => this.store.work());
      if (!work || work.jobId !== jobId || work.revision < revision) {
        void untracked(() => this.store.load(jobId));
      }
    });
    effect(() => {
      const work = this.store.work();
      if (work && work.revision > untracked(() => this.jobRevision())) {
        this.changed.emit(work);
      }
    });
  }

  /** A contact edit affects approval eligibility without changing the job revision. */
  refreshCustomer(): void {
    void this.store.reload();
  }

  private ask(title: string, messageKey: string, confirmKey: string): Promise<boolean> {
    const t = (key: string): string => this.transloco.translate(key);
    return this.confirmService.confirm({
      title,
      message: t(messageKey),
      confirmLabel: t(confirmKey),
      cancelLabel: t('work.cancel'),
      closeLabel: t('app.close'),
      tone: 'danger',
    });
  }

  /** The server refused completion because of this line (Completion.LinesNeedApproval). */
  protected isBlocked(line: JobLineDto): boolean {
    return this.store.blockedLineIds().includes(line.id);
  }

  protected statusTone(status: LineApprovalStatus): IbTagTone {
    return STATUS_TONES[status];
  }

  protected startEditLine(lineId: string): void {
    this.editing.set(lineId);
    setTimeout(() => {
      const host = this.editFormHost()?.nativeElement;
      if (typeof host?.scrollIntoView === 'function') {
        host.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
      }
      host?.querySelector<HTMLElement>('input, select, textarea')?.focus({ preventScroll: true });
    }, 0);
  }

  protected async saveLine(draft: LineDraft): Promise<void> {
    const line = this.editingLine();
    const ok = line ? await this.store.updateLine(line, draft) : await this.store.addLine(draft);
    if (ok) {
      this.editing.set(null);
    }
  }

  protected async removeLine(line: JobLineDto): Promise<void> {
    const jobId = this.store.jobId();
    const confirmed = await this.ask(line.description, 'work.removeLineConfirm', 'work.removeLine');
    // Another job (or workshop) opened while the question was on screen: the answer was about the old one.
    if (confirmed && this.store.jobId() === jobId) {
      await this.store.removeLine(line);
    }
  }

  protected openUsed(line: JobLineDto): void {
    this.usingLine.set(this.usingLine() === line.id ? null : line.id);
    this.usedQuantity.set('');
    this.usedReason.set('');
    this.correction.set(false);
    this.entryId = null;
    this.entryInputs = null;
  }

  protected usedValid(): boolean {
    const quantity = this.usedQuantity();
    const reason = this.usedReason().trim().length;
    if (reason > USED_REASON_MAX) {
      return false;
    }
    return this.correction() ? isValidCorrection(quantity) && reason >= USED_REASON_MIN : isValidQuantity(quantity);
  }

  protected async recordUsed(line: JobLineDto): Promise<void> {
    if (!this.usedValid()) {
      return;
    }
    let confirmDeclined = false;
    if (line.status === 'Declined' && !this.correction()) {
      const jobId = this.store.jobId();
      confirmDeclined = await this.ask(line.description, 'work.usedOnDeclinedConfirm', 'work.recordAnyway');
      // Nothing is recorded against a job the tab stopped showing while the question was open.
      if (!confirmDeclined || this.store.jobId() !== jobId) {
        return;
      }
    }
    const entry = {
      quantity: this.usedQuantity().trim(),
      kind: this.correction() ? ('Correction' as const) : ('Used' as const),
      reason: this.usedReason().trim() || null,
      confirmDeclined,
    };
    const inputs = JSON.stringify([line.id, entry]);
    if (this.entryId === null || this.entryInputs !== inputs) {
      this.entryId = crypto.randomUUID();
      this.entryInputs = inputs;
    }
    const ok = await this.store.recordUsed(line, entry, this.entryId);
    if (ok) {
      this.usingLine.set(null);
      this.entryId = null;
      this.entryInputs = null;
    }
  }
}

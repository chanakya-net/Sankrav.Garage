import {
  ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal, viewChild, type ElementRef,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideSend } from '@lucide/angular';
import { IbButtonDirective, IbErrorBannerComponent } from '@sankrav.garage/ui';
import { firstValueFrom } from 'rxjs';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import type { JobMessageKind, JobMessagesDto, JobMessageStatus, SendJobMessageRequest } from '../../../core/api/messages.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopTime } from '../../../core/jobs/job-presentation';
import { JobService, isRetryableFailure, newClientId } from '../../../core/jobs/job.service';

const STATUS_CHECK_MS = 5_000;
/** About two minutes: enough to see a message leave without asking for ever. */
const MAX_STATUS_CHECKS = 24;
/** Sent is not the end: the delivery receipt follows. An unconfirmed message may still turn out to have arrived. */
const ON_ITS_WAY: readonly JobMessageStatus[] = ['Waiting', 'Queued', 'Sent', 'Unconfirmed'];
/** One request: repeated as it is after a lost reply. */
type Pending = SendJobMessageRequest & { readonly jobId: string };

/** WhatsApp messages to the customer. Nothing is sent until staff press the button. Hidden while messaging is off. */
@Component({
  selector: 'app-job-messages',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbButtonDirective, IbErrorBannerComponent, LucideSend],
  templateUrl: './job-messages.component.html',
})
export class JobMessagesComponent {
  private readonly jobs = inject(JobService);
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);

  readonly job = input.required<JobDetailDto>();
  private readonly jobId = computed(() => this.job().id);

  /** Closing the job changes the answer; a new note does not. An edited customer calls {@link refresh}. */
  private readonly version = computed(() => this.job().revision);
  private readonly refreshes = signal(0);
  private readonly loaded = rxResource({
    params: () => ({ jobId: this.jobId(), version: this.version(), refresh: this.refreshes() }),
    stream: ({ params }) => this.jobs.messages(params.jobId),
  });
  /** The last answer stays on screen while a newer one is on its way. */
  private readonly view = linkedSignal<{ jobId: string; latest?: JobMessagesDto }, JobMessagesDto | undefined>({
    source: () => ({ jobId: this.jobId(), latest: this.loaded.hasValue() ? this.loaded.value() : undefined }),
    computation: ({ jobId, latest }, previous) => latest ?? (previous?.source.jobId === jobId ? previous.value : undefined),
  });
  protected readonly messages = computed(() => {
    const view = this.view();
    return view?.enabled ? view : null;
  });
  private readonly title = viewChild<ElementRef<HTMLElement>>('title');
  protected readonly sending = signal(false);
  protected readonly sendError = signal<string | null>(null);

  /** Kept after a lost reply, so pressing again repeats the same request. */
  private pending: Pending | null = null;
  private statusChecks = 0;

  constructor() {
    effect((onCleanup) => {
      const moving = this.messages()?.messages.some((m) => ON_ITS_WAY.includes(m.status));
      if (!moving || this.loaded.isLoading() || this.statusChecks >= MAX_STATUS_CHECKS) {
        return;
      }
      const timer = setTimeout(() => {
        this.statusChecks++;
        this.loaded.reload();
      }, STATUS_CHECK_MS);
      onCleanup(() => clearTimeout(timer));
    });
  }

  /** The customer was edited: the number or the answer may differ, so an earlier refusal may no longer hold. */
  refresh(): void {
    this.sendError.set(null);
    this.refreshes.update((count) => count + 1);
  }

  protected timeLabel(value: string): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.job().timeZone);
  }

  protected async send(kind: JobMessageKind, recipientKey: string | null): Promise<void> {
    if (this.sending() || recipientKey === null) {
      return;
    }
    this.sending.set(true);
    this.sendError.set(null);
    const jobId = this.jobId();
    const messageId = this.lostRequestId(jobId, kind, recipientKey) ?? newClientId();
    this.pending = { jobId, messageId, kind, recipientKey };
    try {
      const saved = await firstValueFrom(this.jobs.sendMessage(jobId, { messageId, kind, recipientKey }));
      this.pending = null;
      if (this.jobId() === jobId) {
        this.showSaved(saved);
      }
    } catch (err: unknown) {
      const refused = !isRetryableFailure(err);
      if (refused) {
        this.pending = null;
      }
      if (this.jobId() === jobId) {
        if (refused) {
          this.refresh();
        }
        this.sendError.set(extractProblemMessage(err, this.transloco));
      }
    } finally {
      this.sending.set(false);
    }
  }

  /** Another number is another request, and so is a press after the first one showed up in the list (as failed). */
  private lostRequestId(jobId: string, kind: JobMessageKind, recipientKey: string): string | null {
    const lost = this.pending;
    return lost?.jobId === jobId && lost.kind === kind && lost.recipientKey === recipientKey
      && !this.messages()?.messages.some((m) => m.id === lost.messageId) ? lost.messageId : null;
  }

  /** Setting the resource also drops a read still on its way, which would show the time before the message. */
  private showSaved(saved: JobMessagesDto): void {
    this.statusChecks = 0;
    this.loaded.set(saved);
    // The pressed button goes away, so the focus needs a place to stay.
    this.title()?.nativeElement.focus();
  }
}

import {
  ChangeDetectionStrategy, Component, computed, effect, inject, input, linkedSignal, signal, viewChild, type ElementRef,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideSend } from '@lucide/angular';
import { IbButtonDirective, IbErrorBannerComponent } from '@sankrav.garage/ui';
import { firstValueFrom } from 'rxjs';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import type {
  JobMessageBlock, JobMessageDto, JobMessageKind, JobMessagesDto, JobMessageStatus, SendJobMessageRequest,
} from '../../../core/api/messages.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopTime } from '../../../core/jobs/job-presentation';
import { JobService, isRetryableFailure, newClientId } from '../../../core/jobs/job.service';

const STATUS_CHECK_MS = 5_000;
/** A held back message only changes when it leaves or someone stops it. */
const HELD_CHECK_MS = 30_000;
/** About two minutes: enough to see a message leave without asking for ever. */
const MAX_STATUS_CHECKS = 24;
/** Sent is not the end: the delivery receipt follows. An unconfirmed message may still turn out to have arrived. */
const ON_ITS_WAY: readonly JobMessageStatus[] = ['Waiting', 'Queued', 'Sent', 'Unconfirmed'];
/** Only what staff can act on. A closed job and a message already listed need no words. */
const EXPLAINED: readonly JobMessageBlock[] = ['PhoneNotIndian', 'ConsentDeclined', 'ConsentMissing', 'TemplateUnavailable'];
/** One request: repeated as it is after a lost reply. */
type Pending = SendJobMessageRequest & { readonly jobId: string };

/**
 * WhatsApp messages to the customer. The server sends them by itself; a button appears only for one that failed or could
 * not go. Hidden while messaging is off.
 */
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
  /** Several messages are usually blocked for the same reason, which is said once. */
  protected readonly blockedReasons = computed(() => [
    ...new Set(this.messages()?.options.flatMap(({ blocked }) => (blocked && EXPLAINED.includes(blocked) ? [blocked] : []))),
  ]);
  protected readonly sendable = computed(() => this.messages()?.options.filter((option) => option.blocked === null) ?? []);
  private readonly title = viewChild<ElementRef<HTMLElement>>('title');
  protected readonly sending = signal(false);
  protected readonly sendError = signal<string | null>(null);

  /** Kept after a lost reply, so pressing again repeats the same request. */
  private pending: Pending | null = null;
  private statusChecks = 0;
  private failures = 0;
  private failedVersion: number | undefined;
  private followed: string | undefined;

  constructor() {
    effect((onCleanup) => {
      const failure = this.loaded.error();
      if (this.failedVersion !== this.version() || (failure === undefined && !this.loaded.isLoading())) {
        this.failedVersion = this.version();
        this.failures = 0;
      }
      const delay = failure === undefined ? this.nextCheck(this.messages()?.messages ?? []) : this.nextRepeat(failure);
      if (delay === null || this.loaded.isLoading()) {
        return;
      }
      const timer = setTimeout(() => {
        this.failures += failure === undefined ? 0 : 1;
        this.statusChecks++;
        this.loaded.reload();
      }, delay);
      onCleanup(() => clearTimeout(timer));
    });
  }

  /** A read that got no answer is repeated: a message that staff can still stop may be missing on the screen. */
  private nextRepeat(failure: unknown): number | null {
    return isRetryableFailure(failure) && this.failures < MAX_STATUS_CHECKS
      ? Math.min(STATUS_CHECK_MS * 2 ** this.failures, HELD_CHECK_MS) : null;
  }

  /** Two minutes of quick checks for each new message, and slow ones for as long as a message is held back. */
  private nextCheck(messages: readonly JobMessageDto[]): number | null {
    if (messages[0]?.id !== this.followed) {
      this.followed = messages[0]?.id;
      this.statusChecks = 0;
    }
    const moving = messages.filter((m) => ON_ITS_WAY.includes(m.status));
    const held = moving.filter((m) => m.stoppableUntil && Date.parse(m.stoppableUntil) > Date.now() + STATUS_CHECK_MS);
    if (moving.length > held.length && this.statusChecks < MAX_STATUS_CHECKS) {
      return STATUS_CHECK_MS;
    }
    if (held.length === 0) {
      return null;
    }
    // The checks start again when the message leaves.
    this.statusChecks = 0;
    return HELD_CHECK_MS;
  }

  /** The customer was edited: the number or the answer may differ, so an earlier refusal may no longer hold. */
  refresh(): void {
    this.sendError.set(null);
    this.refreshes.update((count) => count + 1);
  }

  protected timeLabel(value: string): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.job().timeZone);
  }

  protected async stop(messageId: string): Promise<void> {
    if (this.sending()) {
      return;
    }
    this.sending.set(true);
    this.sendError.set(null);
    const jobId = this.jobId();
    try {
      const saved = await firstValueFrom(this.jobs.stopMessage(jobId, messageId));
      if (this.jobId() === jobId) {
        this.showSaved(saved);
      }
    } catch (err: unknown) {
      if (this.jobId() === jobId) {
        // It may have left in the meantime, so the screen asks again.
        this.refresh();
        this.sendError.set(extractProblemMessage(err, this.transloco));
      }
    } finally {
      this.sending.set(false);
    }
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

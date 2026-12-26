import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { IbErrorBannerComponent } from '@sankrav.garage/ui';
import type { JobEventDto } from '../../../core/api/jobs.contracts';
import { extractProblemMessage } from '../../../core/api/problem-error';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopTime } from '../../../core/jobs/job-presentation';
import { JobService } from '../../../core/jobs/job.service';
import { JobFieldFormatter, normalizeField } from './job-field-format';

interface HistoryChangeView {
  readonly label: string;
  readonly from: string;
  readonly to: string;
}

interface HistoryEventView {
  readonly id: string;
  readonly kind: string;
  readonly who: string | null;
  readonly when: string;
  readonly changes: readonly HistoryChangeView[];
}

const CODE_EVENTS: ReadonlySet<string> = new Set(['DocumentCodeEmailed', 'DocumentCodeEmailFailed', 'DocumentCodeResent']);

/** Every change shows who made it and when, in the workshop's time zone. */
@Component({
  selector: 'app-job-history',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbErrorBannerComponent],
  templateUrl: './job-history.component.html',
})
export class JobHistoryComponent {
  private readonly jobs = inject(JobService);
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);

  readonly jobId = input.required<string>();
  readonly timeZone = input.required<string>();
  /** Changes whenever the job changes so the list reloads. */
  readonly version = input<string>('');

  /** Reloads whenever the job or its version changes; a newer request replaces one still on its way. */
  private readonly history = rxResource({
    params: () => ({ jobId: this.jobId(), version: this.version() }),
    stream: ({ params }) => this.jobs.history(params.jobId),
  });
  protected readonly events = computed<readonly JobEventDto[]>(() =>
    this.history.hasValue() ? this.history.value() : [],
  );
  protected readonly loading = this.history.isLoading;
  protected readonly errorMessage = computed(() => {
    const error = this.history.error();
    return error ? extractProblemMessage(error, this.transloco) : null;
  });

  protected readonly views = computed<readonly HistoryEventView[]>(() => {
    const locale = this.localization.currentLanguage();
    const format = new JobFieldFormatter(this.transloco, locale);
    return [...this.events()].reverse().map((event) => ({
      id: event.id,
      kind: this.kindLabel(event),
      who: event.memberName,
      when: formatWorkshopTime(event.at, locale, this.timeZone()),
      changes: event.changes.map((change) => ({
        label: format.label(change.field),
        from: this.describe(format, change.field, change.from),
        to: this.describe(format, change.field, change.to),
      })),
    }));
  });

  protected load(): void {
    this.history.reload();
  }

  /** Assignment changes carry display names; null means unassigned. */
  private describe(format: JobFieldFormatter, field: string, raw: string | null): string {
    if (normalizeField(field) === 'assignee' && !raw) {
      return this.transloco.translate('jobs.unassigned');
    }
    return format.value(field, raw);
  }

  /** The same events cover email and WhatsApp. Only the recipient or the method tells them apart. */
  private kindLabel({ kind, changes }: JobEventDto): string {
    const to = (field: string) => changes.find((change) => change.field === field)?.to;
    const isWhatsApp =
      kind === 'DocumentLinkShared' ? to('method') === 'whatsapp' : CODE_EVENTS.has(kind) && to('recipient')?.includes('@') === false;
    const key = `jobs.${isWhatsApp ? 'whatsAppHistory' : 'history'}.${kind}`;
    const translated = this.transloco.translate(key);
    return translated && translated !== key ? translated : kind;
  }
}

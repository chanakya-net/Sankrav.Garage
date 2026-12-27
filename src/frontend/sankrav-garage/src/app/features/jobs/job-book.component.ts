import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideArrowUpRight,
  LucideClipboardList,
  LucideHourglass,
  LucidePackage,
  LucidePanelRightOpen,
  LucidePhone,
  LucidePlus,
  LucideSearch,
  LucideUserCheck,
  LucideUserRound,
  LucideX,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbEmptyStateComponent,
  IbErrorBannerComponent,
} from '@sankrav.garage/ui';
import { AuthService } from '../../core/auth/auth.service';
import { LocalizationService } from '../../core/i18n/localization.service';
import {
  formatWorkshopShort,
  hasDelay,
  isDeskRole,
  isHandoverOverdue,
  statusTone,
} from '../../core/jobs/job-presentation';
import { PlateComponent } from '../../shared/plate.component';
import { DEFAULT_JOB_BOOK_FILTERS, JobBookStore } from './job-book.store';

@Component({
  selector: 'app-job-book',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    TranslocoPipe,
    IbButtonDirective,
    IbEmptyStateComponent,
    IbErrorBannerComponent,
    LucideArrowUpRight,
    LucideHourglass,
    LucidePackage,
    LucidePanelRightOpen,
    LucidePhone,
    LucidePlus,
    PlateComponent,
    LucideSearch,
    LucideUserCheck,
    LucideUserRound,
    LucideX,
  ],
  templateUrl: './job-book.component.html',
  providers: [JobBookStore],
})
export class JobBookComponent {
  protected readonly store = inject(JobBookStore);
  protected readonly auth = inject(AuthService);
  private readonly localization = inject(LocalizationService);
  private readonly transloco = inject(TranslocoService);
  protected readonly clipboardIcon = LucideClipboardList.icon;
  protected readonly hasDelay = hasDelay;
  protected readonly toneFor = statusTone;
  protected readonly focusFilter = signal<'approval' | 'parts' | 'overdue' | null>(null);
  private readonly previewJobId = signal<string | null>(null);

  /** What each row needs to say at a glance: when the car is due, and whether something is holding it up. */
  protected readonly rows = computed(() => {
    const locale = this.localization.currentLanguage();
    const timeZone = this.store.timeZone() ?? 'UTC';
    const now = new Date();
    return this.store.jobs().map((job) => {
      const overdue = isHandoverOverdue(job.expectedHandover, job.workStatus, timeZone, now);
      return {
        ...job,
        overdue,
        late: overdue || job.isAgeing,
        held: hasDelay(job.delayReason),
        dueLabel: job.expectedHandover ? formatDueDate(job.expectedHandover, locale) : '',
        openedLabel: formatWorkshopShort(job.openedAt, locale, timeZone),
      };
    });
  });
  protected readonly counts = computed(() => {
    const all = this.rows();
    return {
      all: all.length,
      approval: all.filter((j) => j.delayReason === 'WaitingForApproval').length,
      parts: all.filter((j) => j.delayReason === 'WaitingForParts').length,
      overdue: all.filter((j) => j.overdue).length,
      ready: all.filter((j) => j.workStatus === 'WorkComplete').length,
    };
  });
  protected readonly showCounts = computed(
    () => !this.store.loading() && !this.store.errorMessage() && this.store.statusFilter() === 'active',
  );
  protected readonly visibleRows = computed(() => {
    const focus = this.focusFilter();
    const all = this.rows();
    if (focus === 'approval') return all.filter((j) => j.delayReason === 'WaitingForApproval');
    if (focus === 'parts') return all.filter((j) => j.delayReason === 'WaitingForParts');
    if (focus === 'overdue') return all.filter((j) => j.overdue);
    return all;
  });
  protected readonly overdueLabel = computed(() => {
    this.localization.currentLanguage();
    const raw = this.transloco.translate('jobs.overdue', { date: '\0' });
    return raw.split(/[,،]/)[0]?.replaceAll('\0', '').trim() || raw.replaceAll('\0', '').trim();
  });
  protected readonly ageingLegend = computed(() => {
    this.localization.currentLanguage();
    return this.transloco.translate('jobs.ageing', { days: this.store.book()?.ageingAfterDays ?? 7 });
  });
  /** Selected row for the desktop quick-preview drawer; auto-clears if filtered away or workshop switched. */
  protected readonly previewJob = computed(() => {
    const id = this.previewJobId();
    return id ? (this.visibleRows().find((job) => job.id === id) ?? null) : null;
  });
  protected readonly canOpenJobs = computed(() => isDeskRole(this.auth.activeWorkshop()?.role));

  constructor() {
    effect(() => {
      const workshopId = this.auth.activeWorkshopId();
      void workshopId;
      untracked(() => {
        this.focusFilter.set(null);
        this.previewJobId.set(null);
      });
    });
  }

  /** Today as the workshop sees it, not the phone's own time zone. */
  protected readonly todayLabel = computed(() => {
    const locale = this.localization.currentLanguage();
    try {
      return new Intl.DateTimeFormat(locale, {
        timeZone: this.store.timeZone(),
        weekday: 'short',
        day: '2-digit',
        month: 'short',
        year: 'numeric',
      }).format(new Date());
    } catch {
      return new Date().toISOString().slice(0, 10);
    }
  });

  protected onSearch(event: Event): void {
    this.store.searchTyped((event.target as HTMLInputElement).value);
  }

  protected onStatusFilter(value: 'active' | 'all' | 'WorkComplete'): void {
    this.focusFilter.set(null);
    this.store.applyFilters({ statusFilter: value });
  }

  protected toggleFocus(focus: 'approval' | 'parts' | 'overdue'): void {
    const next = this.focusFilter() === focus ? null : focus;
    this.focusFilter.set(next);
    if (next !== null && this.store.statusFilter() !== 'active') {
      this.store.applyFilters({ statusFilter: 'active' });
    }
  }

  protected toggleAssignedToMe(): void {
    this.store.applyFilters({ assignedToMe: !this.store.assignedToMe() });
  }

  protected showAllJobs(): void {
    this.focusFilter.set(null);
    this.store.applyFilters({ assignedToMe: false });
  }

  protected clearFilters(): void {
    this.focusFilter.set(null);
    this.previewJobId.set(null);
    this.store.applyFilters(DEFAULT_JOB_BOOK_FILTERS);
  }

  protected selectPreview(jobId: string): void {
    this.previewJobId.update((current) => (current === jobId ? null : jobId));
  }

  protected togglePreview(jobId: string, event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.selectPreview(jobId);
  }

  protected closePreview(): void {
    this.previewJobId.set(null);
  }
}

/** A handover date in a list: weekday, day and month. Calendar dates carry no zone, so format at UTC. */
function formatDueDate(value: string, locale: string): string {
  const parsed = new Date(`${value}T00:00:00Z`);
  if (Number.isNaN(parsed.getTime())) {
    return value;
  }
  try {
    return new Intl.DateTimeFormat(locale, { timeZone: 'UTC', weekday: 'short', day: 'numeric', month: 'short' }).format(parsed);
  } catch {
    return value;
  }
}

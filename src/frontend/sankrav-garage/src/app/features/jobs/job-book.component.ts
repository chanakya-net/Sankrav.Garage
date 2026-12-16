import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideCalendarClock,
  LucideClipboardList,
  LucideHourglass,
  LucidePackage,
  LucidePhone,
  LucidePlus,
  LucideSearch,
  LucideUserCheck,
  LucideUserRound,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbEmptyStateComponent,
  IbErrorBannerComponent,
  IbSelectComponent,
  type IbSelectOption,
} from '@sankrav.garage/ui';
import { JOB_WORK_STATUSES } from '../../core/api/jobs.contracts';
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
import { DEFAULT_JOB_BOOK_FILTERS, JobBookStore, type StatusFilter } from './job-book.store';

@Component({
  selector: 'app-job-book',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    TranslocoPipe,
    IbButtonDirective,
    IbEmptyStateComponent,
    IbErrorBannerComponent,
    IbSelectComponent,
    LucideCalendarClock,
    LucideHourglass,
    LucidePackage,
    LucidePhone,
    LucidePlus,
    PlateComponent,
    LucideSearch,
    LucideUserCheck,
    LucideUserRound,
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
  protected readonly canOpenJobs = computed(() => isDeskRole(this.auth.activeWorkshop()?.role));
  protected readonly statusOptions = computed<readonly IbSelectOption<StatusFilter>[]>(() => {
    this.localization.currentLanguage();
    return [
      { value: 'active', label: this.transloco.translate('jobs.filter.active') },
      ...JOB_WORK_STATUSES.map((status) => ({
        value: status,
        label: this.transloco.translate(`jobs.status.${status}`),
      })),
      { value: 'all', label: this.transloco.translate('jobs.filter.all') },
    ];
  });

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

  protected onStatusFilter(value: StatusFilter): void {
    this.store.applyFilters({ statusFilter: value });
  }

  protected toggleAssignedToMe(): void {
    this.store.applyFilters({ assignedToMe: !this.store.assignedToMe() });
  }

  protected showAllJobs(): void {
    this.store.applyFilters({ assignedToMe: false });
  }

  protected clearFilters(): void {
    this.store.applyFilters(DEFAULT_JOB_BOOK_FILTERS);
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

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideClipboardList } from '@lucide/angular';
import {
  IbCardComponent,
  IbEmptyStateComponent,
  IbPageHeaderComponent,
  IbTagComponent,
} from '@sankrav.garage/ui';
import { AuthService } from '../../core/auth/auth.service';
import { LocalizationService } from '../../core/i18n/localization.service';

@Component({
  selector: 'app-job-book',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbPageHeaderComponent, IbCardComponent, IbEmptyStateComponent, IbTagComponent],
  template: `
    <section class="grid gap-5">
      <ib-page-header [title]="'jobs.title' | transloco" [subtitle]="todayLabel()">
        @if (auth.activeWorkshop()?.role; as role) {
          <ib-tag ibHeaderActions tone="primary" data-testid="active-role-badge">
            {{ 'jobs.activeRole' | transloco }}: {{ ('roles.' + role) | transloco }}
          </ib-tag>
        }
      </ib-page-header>

      <ib-card>
        <ib-empty-state
          [icon]="clipboardIcon"
          [title]="'jobs.emptyTitle' | transloco"
          [description]="'jobs.emptyBody' | transloco" />
      </ib-card>
    </section>
  `,
})
export class JobBookComponent {
  protected readonly auth = inject(AuthService);
  private readonly localization = inject(LocalizationService);
  protected readonly clipboardIcon = LucideClipboardList.icon;

  protected readonly todayLabel = computed(() => {
    const locale = this.localization.currentLanguage();
    try {
      return new Intl.DateTimeFormat(locale, {
        weekday: 'short',
        day: '2-digit',
        month: 'short',
        year: 'numeric',
      }).format(new Date());
    } catch {
      return new Date().toISOString().slice(0, 10);
    }
  });
}

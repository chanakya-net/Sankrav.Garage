import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideBell } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { firstValueFrom } from 'rxjs';
import type { StaffAlertDto } from '../../core/api/work.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { WorkService } from '../../core/work/work.service';

/** How often the bell asks for new alerts while the app is on screen. */
export const ALERT_POLL_MS = 60_000;

/**
 * The bell in the header: approvals answered, requests expired or locked, emails that failed, and requests a
 * mechanic sent. It asks once a minute while the app is visible and someone is signed in, and once more when the app
 * comes back. Switching workshop empties it at once and asks the new workshop; signing out empties it and stops asking.
 * The list closes on Escape or a tap anywhere outside it.
 */
@Component({
  selector: 'app-alerts-bell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbButtonDirective, LucideBell],
  templateUrl: './alerts-bell.component.html',
  host: {
    '(document:keydown.escape)': 'closeOnEscape()',
    '(document:click)': 'closeOnOutsideClick($event)',
  },
})
export class AlertsBellComponent {
  private readonly api = inject(WorkService);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  /** The workshop whose alerts show: null once signed out. Token refreshes do not change it. */
  private readonly workshopId = computed(() => (this.auth.session() ? this.auth.activeWorkshopId() : null));
  /** Bumped on every workshop change or sign-out, so an answer for the old workshop is dropped. */
  private generation = 0;

  protected readonly open = signal(false);
  protected readonly unread = signal(0);
  protected readonly alerts = signal<readonly StaffAlertDto[]>([]);

  constructor() {
    const timer = setInterval(() => {
      if (globalThis.document?.visibilityState !== 'hidden') {
        void this.refresh();
      }
    }, ALERT_POLL_MS);
    effect(() => {
      const workshopId = this.workshopId();
      untracked(() => {
        this.generation++;
        this.open.set(false);
        this.unread.set(0);
        this.alerts.set([]);
        if (workshopId) {
          void this.refresh();
        }
      });
    });
    const onVisible = (): void => {
      if (globalThis.document?.visibilityState === 'visible') {
        void this.refresh();
      }
    };
    globalThis.document?.addEventListener('visibilitychange', onVisible);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      globalThis.document?.removeEventListener('visibilitychange', onVisible);
    });
  }

  protected params(alert: StaffAlertDto): Record<string, unknown> {
    return {
      version: alert.estimateVersion ?? '',
      approved: alert.approvedCount ?? 0,
      declined: alert.declinedCount ?? 0,
    };
  }

  protected toggle(): void {
    this.open.update((value) => !value);
    if (this.open()) {
      void this.refresh();
    }
  }

  protected closeOnEscape(): void {
    if (this.open()) {
      this.open.set(false);
      this.host.nativeElement.querySelector<HTMLButtonElement>('[data-testid="alerts-bell"]')?.focus();
    }
  }

  protected closeOnOutsideClick(event: Event): void {
    if (this.open() && event.target instanceof Node && !this.host.nativeElement.contains(event.target)) {
      this.open.set(false);
    }
  }

  protected async openAlert(alert: StaffAlertDto): Promise<void> {
    this.open.set(false);
    const generation = this.generation;
    if (!alert.readAt) {
      await firstValueFrom(this.api.markAlertRead(alert.id)).catch(() => undefined);
      // The person switched workshop or signed out meanwhile: the old workshop's job must not open.
      if (generation !== this.generation) {
        return;
      }
      void this.refresh();
    }
    await this.router.navigate(['/app/jobs', alert.jobId]);
  }

  protected async readAll(): Promise<void> {
    await firstValueFrom(this.api.markAllAlertsRead()).catch(() => undefined);
    await this.refresh();
  }

  private async refresh(): Promise<void> {
    if (!this.workshopId()) {
      return;
    }
    const generation = this.generation;
    try {
      const result = await firstValueFrom(this.api.listAlerts());
      if (generation !== this.generation) {
        return;
      }
      this.unread.set(result.unreadCount);
      this.alerts.set(result.alerts);
    } catch {
      // A missed poll is fine; the next one tries again.
    }
  }
}

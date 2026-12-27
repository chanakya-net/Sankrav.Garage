import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map, startWith } from 'rxjs';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideClipboardList,
  LucideCloudUpload,
  LucideLogOut,
  LucidePlusCircle,
  LucideSlidersHorizontal,
  LucideTriangleAlert,
  LucideUsers,
  LucideX,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbConfirmService,
  IbSelectComponent,
  type IbSelectOption,
  IbThemeToggleComponent,
} from '@sankrav.garage/ui';
import { OwnerVerification } from '../auth/owner-verification';
import { PortalLinkComponent } from '../auth/portal-link.component';
import { AuthService } from '../../core/auth/auth.service';
import { isDeskRole } from '../../core/jobs/job-presentation';
import { OutboxService } from '../../core/outbox/outbox.service';
import { LanguageSwitcherComponent } from '../../shared/language-switcher.component';
import { AlertsBellComponent } from './alerts-bell.component';
import { OutboxBarComponent } from './outbox-bar.component';

@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    PortalLinkComponent,
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    TranslocoPipe,
    IbButtonDirective,
    IbSelectComponent,
    IbThemeToggleComponent,
    LucideClipboardList,
    LucideCloudUpload,
    LucidePlusCircle,
    LucideTriangleAlert,
    LucideUsers,
    LucideLogOut,
    LucideSlidersHorizontal,
    LucideX,
    LanguageSwitcherComponent,
    OutboxBarComponent,
    AlertsBellComponent,
  ],
  templateUrl: './app-shell.component.html',
})
export class AppShellComponent {
  protected readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly verification = inject(OwnerVerification);
  protected readonly switchCancelled = signal(
    (this.router.currentNavigation()?.extras.info as { switchCancelled?: boolean } | undefined)?.switchCancelled === true,
  );
  protected readonly switchFailed = signal(false);
  protected readonly switching = signal(false);
  protected readonly outbox = inject(OutboxService);
  private readonly confirm = inject(IbConfirmService);
  private readonly transloco = inject(TranslocoService);
  protected readonly mobileMenuOpen = signal(false);

  protected readonly canOpenJobs = computed(() => isDeskRole(this.auth.activeWorkshop()?.role));
  protected readonly userInitials = computed(() => {
    const name = this.auth.user()?.displayName?.trim() ?? '';
    if (!name) return '?';
    const parts = name.split(/\s+/).slice(0, 2);
    return parts.map((p) => p[0]?.toUpperCase() ?? '').join('');
  });
  private readonly currentUrl = toSignal(
    this.router.events.pipe(
      filter((e): e is NavigationEnd => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects),
      startWith(this.router.url),
    ),
    { initialValue: this.router.url },
  );
  protected readonly isJobBookRoute = computed(() => {
    const path = this.currentUrl().split('?')[0] ?? '';
    return path === '/app/jobs' || (path.startsWith('/app/jobs/') && !path.startsWith('/app/jobs/new'));
  });

  protected readonly workshopOptions = computed<readonly IbSelectOption<string>[]>(() =>
    this.auth.workshops().map((ws) => ({ label: ws.name, value: ws.workshopId })),
  );

  protected toggleMobileMenu(): void {
    this.mobileMenuOpen.update((open) => !open);
  }

  /**
   * Items waiting on the phone stay there for this person and upload when they sign in again; warn first
   * so nobody signs out thinking the photos are saved (flow 3). The sign-out itself still clears at once.
   */
  protected async signOut(): Promise<void> {
    this.mobileMenuOpen.set(false);
    const userId = this.auth.user()?.id;
    const pending = userId ? await this.outbox.pendingForUser(userId).catch(() => 0) : 0;
    if (pending > 0) {
      const leave = await this.confirm.confirm({
        title: this.transloco.translate('outbox.signOutTitle'),
        message: this.transloco.translate('outbox.signOutMessage', { count: pending }),
        confirmLabel: this.transloco.translate('outbox.signOutConfirm'),
        cancelLabel: this.transloco.translate('outbox.stay'),
        tone: 'danger',
      });
      if (!leave) {
        return;
      }
    }
    await this.auth.signOut();
  }

  protected async onSelectWorkshop(workshopId: string): Promise<void> {
    if (workshopId && !this.switching() && workshopId !== this.auth.activeWorkshop()?.workshopId) {
      this.switching.set(true);
      this.switchFailed.set(false);
      this.switchCancelled.set(false);
      this.mobileMenuOpen.set(false);
      // Leave the current page first: intake drafts, open jobs and owner-only pages belong to the old
      // workshop and must not load again with the new one's role.
      await this.router.navigate(['/app/jobs']);
      try {
        await this.verification.select(workshopId);
      } catch {
        this.switchFailed.set(true);
      } finally {
        this.switching.set(false);
      }
    }
  }
}

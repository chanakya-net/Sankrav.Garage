import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import {
  LucideClipboardList,
  LucideLogOut,
  LucideSlidersHorizontal,
  LucideUsers,
  LucideX,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbSelectComponent,
  type IbSelectOption,
  IbThemeToggleComponent,
} from '@sankrav.garage/ui';
import { AuthService } from '../../core/auth/auth.service';
import { LanguageSwitcherComponent } from '../../shared/language-switcher.component';

@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    TranslocoPipe,
    IbButtonDirective,
    IbSelectComponent,
    IbThemeToggleComponent,
    LucideClipboardList,
    LucideUsers,
    LucideLogOut,
    LucideSlidersHorizontal,
    LucideX,
    LanguageSwitcherComponent,
  ],
  template: `
    <div class="flex min-h-dvh bg-[var(--ib-bg)] text-[var(--ib-ink)]">
      <aside class="hidden w-64 shrink-0 flex-col border-e border-[var(--ib-border)] bg-[var(--ib-rail)] md:flex">
        <div class="flex h-16 items-center border-b border-[var(--ib-border)] px-5">
          <img class="garage-wordmark h-6 w-auto max-w-[180px]" src="brand/logo.svg" [alt]="'app.name' | transloco" />
        </div>

        @if (workshopOptions().length > 1) {
          <div class="border-b border-[var(--ib-border)] px-4 py-3.5">
            <p class="mb-1.5 text-xs font-semibold text-[var(--ib-muted)]">{{ 'nav.switchWorkshop' | transloco }}</p>
            <ib-select
              size="sm"
              [options]="workshopOptions()"
              [value]="auth.activeWorkshop()?.workshopId ?? null"
              [ariaLabel]="'nav.switchWorkshop' | transloco"
              (valueChange)="onSelectWorkshop($event)" />
          </div>
        }

        <nav [attr.aria-label]="'nav.primary' | transloco" class="flex-1 space-y-1 p-3">
          <a
            routerLink="/app/jobs"
            routerLinkActive="bg-[var(--ib-primary-soft)] text-[var(--ib-primary-ink)]"
            class="flex min-h-[44px] items-center gap-3 rounded-[var(--ib-radius-md)] px-3 text-sm font-semibold
                   text-[var(--ib-ink-2)] no-underline hover:bg-[var(--ib-surface-2)]">
            <svg lucideClipboardList [size]="18" aria-hidden="true"></svg>
            <span>{{ 'nav.jobs' | transloco }}</span>
          </a>

          @if (auth.isOwner()) {
            <a
              routerLink="/app/staff"
              routerLinkActive="bg-[var(--ib-primary-soft)] text-[var(--ib-primary-ink)]"
              class="flex min-h-[44px] items-center gap-3 rounded-[var(--ib-radius-md)] px-3 text-sm font-semibold
                     text-[var(--ib-ink-2)] no-underline hover:bg-[var(--ib-surface-2)]">
              <svg lucideUsers [size]="18" aria-hidden="true"></svg>
              <span>{{ 'nav.staff' | transloco }}</span>
            </a>
          }
        </nav>
      </aside>

      <div class="flex min-w-0 flex-1 flex-col">
        <header class="sticky top-0 z-20 border-b border-[var(--ib-border)] bg-[var(--ib-surface)]">
          <div class="mx-auto flex h-16 max-w-5xl items-center justify-between gap-3 px-4 sm:px-6">
            <div class="flex min-w-0 items-center gap-2.5">
              <img
                class="garage-symbol h-7 w-7 shrink-0 object-contain md:hidden"
                src="brand/symbol.svg"
                alt=""
                aria-hidden="true" />
              <div class="min-w-0">
                <p class="truncate text-sm font-bold leading-tight text-[var(--ib-ink)]">
                  {{ auth.activeWorkshop()?.name }}
                </p>
                <p class="truncate text-xs text-[var(--ib-muted)]">
                  {{ auth.user()?.displayName }}
                  @if (auth.activeWorkshop()?.role; as role) {
                    <span> / {{ ('roles.' + role) | transloco }}</span>
                  }
                </p>
              </div>
            </div>

            <div class="flex shrink-0 items-center gap-2">
              <div class="hidden items-center gap-2 md:flex">
                <app-language-switcher />
                <ib-theme-toggle
                  mode="cycle"
                  [ariaLabel]="'theme.cycle' | transloco"
                  [appearanceLabel]="'theme.appearance' | transloco"
                  [modeLabel]="'theme.mode' | transloco"
                  [paletteLabel]="'theme.palette' | transloco"
                  [lightLabel]="'theme.light' | transloco"
                  [darkLabel]="'theme.dark' | transloco"
                  [systemLabel]="'theme.system' | transloco" />
              </div>

              <div class="md:hidden">
                <button
                  ibButton
                  variant="ghost"
                  size="icon"
                  type="button"
                  [attr.aria-label]="'app.menuLabel' | transloco"
                  [attr.aria-expanded]="mobileMenuOpen()"
                  (click)="toggleMobileMenu()">
                  @if (mobileMenuOpen()) {
                    <svg lucideX [size]="18" aria-hidden="true"></svg>
                  } @else {
                    <svg lucideSlidersHorizontal [size]="18" aria-hidden="true"></svg>
                  }
                </button>
              </div>

              <button
                ibButton
                variant="secondary"
                size="sm"
                type="button"
                data-testid="sign-out-button"
                [attr.aria-label]="'app.signOut' | transloco"
                (click)="signOut()">
                <svg lucideLogOut [size]="15" aria-hidden="true"></svg>
                <span>{{ 'app.signOut' | transloco }}</span>
              </button>
            </div>
          </div>

          @if (mobileMenuOpen()) {
            <div class="border-t border-[var(--ib-border)] bg-[var(--ib-surface-2)] px-4 py-3 md:hidden">
              <div class="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-3">
                @if (workshopOptions().length > 1) {
                  <div class="min-w-[160px] flex-1">
                    <ib-select
                      size="sm"
                      [options]="workshopOptions()"
                      [value]="auth.activeWorkshop()?.workshopId ?? null"
                      [ariaLabel]="'nav.switchWorkshop' | transloco"
                      (valueChange)="onSelectWorkshop($event)" />
                  </div>
                }
                <div class="ms-auto flex items-center gap-2">
                  <app-language-switcher />
                  <ib-theme-toggle
                    mode="cycle"
                    [ariaLabel]="'theme.cycle' | transloco"
                    [appearanceLabel]="'theme.appearance' | transloco"
                    [modeLabel]="'theme.mode' | transloco"
                    [paletteLabel]="'theme.palette' | transloco"
                    [lightLabel]="'theme.light' | transloco"
                    [darkLabel]="'theme.dark' | transloco"
                    [systemLabel]="'theme.system' | transloco" />
                </div>
              </div>
            </div>
          }
        </header>

        <main class="mx-auto w-full max-w-5xl flex-1 px-4 py-6 pb-28 sm:px-6 md:py-8 md:pb-12">
          <router-outlet />
        </main>

        <nav
          [attr.aria-label]="'nav.primary' | transloco"
          class="fixed inset-x-0 bottom-0 z-20 border-t border-[var(--ib-border)] bg-[var(--ib-surface)] md:hidden"
          style="padding-bottom: env(safe-area-inset-bottom, 0px)">
          <div class="mx-auto flex max-w-5xl items-stretch">
            <a
              routerLink="/app/jobs"
              routerLinkActive="border-t-2 border-[var(--ib-primary)] text-[var(--ib-primary-ink)]"
              class="flex min-h-[56px] flex-1 flex-col items-center justify-center gap-1 border-t-2 border-transparent
                     text-xs font-semibold text-[var(--ib-muted)] no-underline">
              <svg lucideClipboardList [size]="20" aria-hidden="true"></svg>
              <span>{{ 'nav.jobs' | transloco }}</span>
            </a>

            @if (auth.isOwner()) {
              <a
                routerLink="/app/staff"
                routerLinkActive="border-t-2 border-[var(--ib-primary)] text-[var(--ib-primary-ink)]"
                class="flex min-h-[56px] flex-1 flex-col items-center justify-center gap-1 border-t-2 border-transparent
                       text-xs font-semibold text-[var(--ib-muted)] no-underline">
                <svg lucideUsers [size]="20" aria-hidden="true"></svg>
                <span>{{ 'nav.staff' | transloco }}</span>
              </a>
            }
          </div>
        </nav>
      </div>
    </div>
  `,
})
export class AppShellComponent {
  protected readonly auth = inject(AuthService);
  protected readonly mobileMenuOpen = signal(false);

  protected readonly workshopOptions = computed<readonly IbSelectOption<string>[]>(() =>
    this.auth.workshops().map((ws) => ({ label: ws.name, value: ws.workshopId })),
  );

  protected toggleMobileMenu(): void {
    this.mobileMenuOpen.update((open) => !open);
  }

  protected async signOut(): Promise<void> {
    this.mobileMenuOpen.set(false);
    await this.auth.signOut();
  }

  protected async onSelectWorkshop(workshopId: string): Promise<void> {
    if (workshopId && workshopId !== this.auth.activeWorkshop()?.workshopId) {
      this.mobileMenuOpen.set(false);
      await this.auth.refresh(workshopId);
    }
  }
}

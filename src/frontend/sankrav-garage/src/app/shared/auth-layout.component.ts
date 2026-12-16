import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbThemeToggleComponent } from '@sankrav.garage/ui';
import { LanguageSwitcherComponent } from './language-switcher.component';

@Component({
  selector: 'app-auth-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbThemeToggleComponent, LanguageSwitcherComponent],
  template: `
    <section class="ib-auth-shell">
      <div class="ib-auth-stage">
        <main class="ib-auth-main">
          <article class="ib-auth-card">
            <div class="ib-auth-topbar">
              <img
                class="garage-wordmark ib-auth-topbar__brand"
                src="brand/logo.svg"
                [alt]="'app.name' | transloco" />
              <div class="ib-auth-topbar__controls">
                <ng-content select="[auth-header-extra]" />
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

            <ng-content />

            @if (loading()) {
              <div class="ib-auth-form-overlay" aria-live="polite">
                <span class="ib-auth-spinner" role="status"></span>
              </div>
            }
          </article>
        </main>

        <aside class="ib-auth-visual" aria-hidden="true">
          <img class="garage-wordmark ib-auth-brand" src="brand/logo.svg" [alt]="'app.name' | transloco" />
          <div class="ib-auth-visual__copy">
            <p class="ib-auth-visual__eyebrow">{{ 'app.tagline' | transloco }}</p>
            <p class="ib-auth-visual__title">{{ 'auth.panelHeading' | transloco }}</p>
          </div>
          <p class="ib-auth-visual__meta">{{ 'app.name' | transloco }}</p>
        </aside>
      </div>
    </section>
  `,
})
export class AuthLayoutComponent {
  readonly loading = input(false);
}

import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { IdentityNavigation } from './identity-navigation';

@Component({
  selector: 'app-portal-link',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe],
  template: `
    <button type="button" class="ib-auth-link min-h-[44px] text-sm" (click)="open()">
      {{ 'auth.everywhere' | transloco }}
    </button>
    @if (failed()) { <p role="alert">{{ 'auth.unavailable' | transloco }}</p> }
  `,
})
export class PortalLinkComponent {
  private readonly identity = inject(IdentityNavigation);
  protected readonly failed = signal(false);

  protected async open(): Promise<void> {
    try {
      location.assign(new URL('/Account/Devices', (await this.identity.bootstrap()).accountPortal));
    } catch {
      this.failed.set(true);
    }
  }
}

import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { AuthService } from '../../core/auth/auth.service';
import { takeEntry } from '../../core/auth/identity-entry';
import { isSharedPhone, setSharedPhone } from '../../core/auth/shared-phone';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';
import { IdentityNavigation, type Refusal, appLink } from './identity-navigation';

@Component({
  selector: 'app-sign-in',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, TranslocoPipe, IbButtonDirective, AuthLayoutComponent],
  templateUrl: './sign-in.component.html',
})
export class SignInComponent {
  protected readonly auth = inject(AuthService);
  private readonly identity = inject(IdentityNavigation);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly route = inject(ActivatedRoute).snapshot;
  protected readonly path = this.route.routeConfig?.path;
  protected readonly shared = signal(isSharedPhone());
  protected readonly remember = signal(false);
  protected readonly busy = signal(false);
  protected readonly joined = signal(false);
  protected readonly outcome = signal<Refusal | null>(null);
  protected readonly security = signal('');
  protected readonly returnUrl = signal('');

  constructor() {
    const params = this.route.queryParamMap;
    if (this.path === 'join' || this.path === 'app-sign-in') {
      void this.start(this.path === 'join' ? 'join' : 'app');
    } else if (this.path === 'two-step') {
      void this.refused('second-factor-needed');
    } else if (this.path === 'sign-in' && (params.has('error') || params.has('complete'))) {
      history.replaceState(history.state, '', '/sign-in');
      if (params.get('complete') === '1' && !params.has('error')) {
        void this.complete();
      } else {
        this.identity.discard();
        void this.refused(params.get('error') === 'contact_required' ? 'email-needed' : 'restart');
      }
    }
  }

  protected toggleShared(): void {
    try {
      setSharedPhone(!this.shared());
      this.shared.set(isSharedPhone());
      this.remember.set(false);
      if (this.shared()) this.auth.clearLocalState();
    } catch {
      this.shared.set(true);
      this.outcome.set('unavailable');
    }
  }

  protected async start(mode: 'web' | 'app' | 'join' = 'web'): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const navigation = await this.identity.start({
        mode, entry: takeEntry(), shared: this.shared(), forceFresh: this.outcome() === 'second-factor-needed',
        remember: this.remember(),
      });
      if (!this.destroyRef.destroyed) location.assign(navigation);
    } catch (error) {
      this.outcome.set(error instanceof HttpErrorResponse && error.status !== 400 ? 'unavailable' : 'restart');
      this.busy.set(false);
    }
  }

  protected async choose(workshopId: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    const session = await this.auth.refresh(workshopId);
    if (session?.activeWorkshop?.workshopId === workshopId) {
      await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
    } else if (!this.auth.session()) {
      await this.router.navigateByUrl('/sign-in', { replaceUrl: true });
    }
    this.busy.set(false);
  }

  private async complete(): Promise<void> {
    this.busy.set(true);
    try {
      const { result, mode, remember } = await this.identity.complete();
      if (this.destroyRef.destroyed) return;
      if (result.outcome === 'app-return') {
        const link = appLink(result.returnUrl);
        this.returnUrl.set(link);
        location.assign(link);
      } else if (result.outcome === 'signed-in') {
        await this.auth.acceptSession(result.session, remember);
        if (mode === 'join') {
          this.joined.set(true);
          return;
        }
        const chooser = result.session.workshops.length > 1;
        const destination = result.session.activeWorkshop ? '/app/jobs' : '/workshop-setup';
        await this.router.navigateByUrl(chooser ? '/choose-workshop' : destination, { replaceUrl: true });
      } else {
        await this.refused(result.outcome);
      }
    } catch (error) {
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      this.outcome.set(status === 401 ? 'wrong-tab' : status === 503 ? 'unavailable' : 'restart');
    } finally {
      this.busy.set(false);
    }
  }

  private async refused(reason: Refusal): Promise<void> {
    this.outcome.set(reason);
    if (reason === 'second-factor-needed' || reason === 'email-needed') {
      const path = reason === 'email-needed' ? '/Account/PersonalDetails' : '/Account/Security';
      try {
        this.security.set(new URL(path, (await this.identity.bootstrap()).accountPortal).href);
      } catch {
        this.outcome.set('unavailable');
      }
    }
  }
}

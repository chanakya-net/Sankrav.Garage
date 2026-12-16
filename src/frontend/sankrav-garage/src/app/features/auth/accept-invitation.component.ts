import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideEye, LucideEyeOff } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemCode, extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-accept-invitation',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    RouterLink,
    TranslocoPipe,
    IbButtonDirective,
    LucideEye,
    LucideEyeOff,
    AuthLayoutComponent,
  ],
  template: `
    <app-auth-layout [loading]="submitting()">
      <header class="ib-auth-header">
        <h1>{{ 'auth.acceptTitle' | transloco }}</h1>
        <p>{{ 'auth.acceptSubtitle' | transloco }}</p>
      </header>

      <form class="ib-auth-body" [formGroup]="form" (ngSubmit)="submit()">
        @if (errorMessage()) {
          <div role="alert" class="ib-auth-alert ib-auth-alert--danger space-y-2">
            <p class="font-medium">{{ errorMessage() }}</p>
            @if (signInRequired()) {
              <a
                ibButton
                variant="secondary"
                size="sm"
                routerLink="/sign-in"
                [queryParams]="{ redirect: '/accept-invitation?token=' + token }">
                {{ 'auth.signInToAccept' | transloco }}
              </a>
            } @else if (inviteExpired()) {
              <p class="text-xs opacity-90">{{ 'auth.inviteExpiredHelp' | transloco }}</p>
            }
          </div>
        }

        @if (!auth.isAuthenticated()) {
          <div class="ib-auth-field">
            <label for="invite-name">{{ 'auth.displayName' | transloco }}</label>
            <input id="invite-name" class="ib-input" type="text" autocomplete="name" formControlName="displayName" />
          </div>

          <div class="ib-auth-field">
            <label for="invite-password">{{ 'auth.password' | transloco }}</label>
            <div class="ib-auth-password-wrap">
              <input
                id="invite-password"
                class="ib-input"
                [type]="showPassword() ? 'text' : 'password'"
                autocomplete="new-password"
                formControlName="password" />
              <button
                type="button"
                class="ib-auth-password-toggle"
                [attr.aria-label]="(showPassword() ? 'auth.hidePassword' : 'auth.showPassword') | transloco"
                [attr.aria-pressed]="showPassword()"
                (click)="togglePassword()">
                @if (showPassword()) {
                  <svg lucideEyeOff [size]="18" aria-hidden="true"></svg>
                } @else {
                  <svg lucideEye [size]="18" aria-hidden="true"></svg>
                }
              </button>
            </div>
          </div>
        }

        <button
          ibButton
          variant="primary"
          size="lg"
          type="submit"
          class="w-full"
          [disabled]="submitting() || !token"
          [loading]="submitting()">
          {{ (submitting() ? 'app.loading' : 'auth.acceptButton') | transloco }}
        </button>
      </form>

      <footer class="ib-auth-footer">
        <a routerLink="/sign-in" class="ib-auth-link">
          {{ 'auth.signInLink' | transloco }}
        </a>
      </footer>
    </app-auth-layout>
  `,
})
export class AcceptInvitationComponent {
  protected readonly auth = inject(AuthService);
  private readonly fb = inject(FormBuilder);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly transloco = inject(TranslocoService);

  protected readonly token = this.route.snapshot.queryParamMap.get('token') ?? '';
  protected readonly submitting = signal(false);
  protected readonly showPassword = signal(false);
  protected readonly signInRequired = signal(false);
  protected readonly inviteExpired = signal(false);
  protected readonly errorMessage = signal<string | null>(null);

  protected readonly form = this.fb.nonNullable.group({
    displayName: ['', [Validators.maxLength(160)]],
    password: ['', [Validators.minLength(8)]],
  });

  protected togglePassword(): void {
    this.showPassword.update((v) => !v);
  }

  protected async submit(): Promise<void> {
    if (!this.token || this.submitting()) {
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    this.signInRequired.set(false);
    this.inviteExpired.set(false);
    const { displayName, password } = this.form.getRawValue();

    try {
      await this.auth.acceptInvitation({
        token: this.token,
        displayName: displayName.trim() || undefined,
        password: password || undefined,
      });
      await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
    } catch (err: unknown) {
      const code = extractProblemCode(err);
      this.signInRequired.set(code === 'Invitation.SignInRequired');
      this.inviteExpired.set(code === 'Invitation.InvalidOrExpired');
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }
}

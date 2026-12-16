import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideEye, LucideEyeOff } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-sign-in',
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
        <h1>{{ 'auth.signInTitle' | transloco }}</h1>
        <p>{{ 'auth.signInSubtitle' | transloco }}</p>
      </header>

      <form class="ib-auth-body" [formGroup]="form" (ngSubmit)="submit()">
        @if (errorMessage()) {
          <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
        }

        <div class="ib-auth-field">
          <label for="signin-email">{{ 'auth.email' | transloco }}</label>
          <input
            id="signin-email"
            class="ib-input"
            type="email"
            autocomplete="email"
            [attr.aria-invalid]="form.controls.email.touched && form.controls.email.invalid"
            formControlName="email" />
          @if (form.controls.email.touched && form.controls.email.invalid) {
            <p class="ib-auth-field-error" role="alert">
              {{ (form.controls.email.hasError('email') ? 'errors.invalidEmail' : 'errors.fieldRequired') | transloco }}
            </p>
          }
        </div>

        <div class="ib-auth-field">
          <label for="signin-password">{{ 'auth.password' | transloco }}</label>
          <div class="ib-auth-password-wrap">
            <input
              id="signin-password"
              class="ib-input"
              [type]="showPassword() ? 'text' : 'password'"
              autocomplete="current-password"
              [attr.aria-invalid]="form.controls.password.touched && form.controls.password.invalid"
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
          @if (form.controls.password.touched && form.controls.password.invalid) {
            <p class="ib-auth-field-error" role="alert">{{ 'errors.fieldRequired' | transloco }}</p>
          }
        </div>

        <div class="ib-auth-row">
          <label class="inline-flex min-h-[44px] cursor-pointer items-center gap-2 text-xs font-medium text-[var(--ib-ink-2)]">
            <input type="checkbox" class="h-4 w-4 accent-[var(--ib-primary)]" formControlName="rememberMe" />
            <span>{{ 'auth.rememberMe' | transloco }}</span>
          </label>
          <a routerLink="/password-reset" class="ib-auth-link">
            {{ 'auth.forgotPassword' | transloco }}
          </a>
        </div>

        <button
          ibButton
          variant="primary"
          size="lg"
          type="submit"
          class="w-full"
          [disabled]="submitting()"
          [loading]="submitting()">
          {{ (submitting() ? 'app.loading' : 'auth.signInButton') | transloco }}
        </button>
      </form>

      <footer class="ib-auth-footer">
        <span>{{ 'auth.noAccount' | transloco }}</span>
        <a routerLink="/sign-up" class="ib-auth-link">
          {{ 'auth.createAccountLink' | transloco }}
        </a>
      </footer>
    </app-auth-layout>
  `,
})
export class SignInComponent {
  private readonly fb = inject(FormBuilder);
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly transloco = inject(TranslocoService);

  protected readonly submitting = signal(false);
  protected readonly showPassword = signal(false);
  protected readonly errorMessage = signal<string | null>(null);

  protected readonly form = this.fb.nonNullable.group({
    email: [this.auth.getLastRememberedEmail(), [Validators.required, Validators.email]],
    password: ['', [Validators.required]],
    rememberMe: [false],
  });

  protected togglePassword(): void {
    this.showPassword.update((v) => !v);
  }

  protected async submit(): Promise<void> {
    if (this.form.invalid || this.submitting()) {
      this.form.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    const { email, password, rememberMe } = this.form.getRawValue();

    try {
      const session = await this.auth.signIn(email.trim(), password, undefined, rememberMe);
      const redirect = this.safeRedirectUrl();
      const target = redirect ?? (session.activeWorkshop ? '/app/jobs' : '/workshop-setup');
      await this.router.navigateByUrl(target, { replaceUrl: true });
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco, 'errors.invalidCredentials'));
    } finally {
      this.submitting.set(false);
    }
  }

  private safeRedirectUrl(): string | null {
    const candidate = this.route.snapshot.queryParamMap.get('redirect');
    if (!candidate || !candidate.startsWith('/') || candidate.startsWith('//')) {
      return null;
    }
    return candidate;
  }
}

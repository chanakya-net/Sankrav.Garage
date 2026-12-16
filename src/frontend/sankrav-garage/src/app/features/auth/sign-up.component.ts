import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideEye, LucideEyeOff } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-sign-up',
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
      @if (!awaitingCode()) {
        <header class="ib-auth-header">
          <h1>{{ 'auth.signUpTitle' | transloco }}</h1>
          <p>{{ 'auth.signUpSubtitle' | transloco }}</p>
        </header>

        <form class="ib-auth-body" [formGroup]="registerForm" (ngSubmit)="submitRegistration()">
          @if (errorMessage()) {
            <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
          }

          <div class="ib-auth-field">
            <label for="signup-name">{{ 'auth.displayName' | transloco }}</label>
            <input
              id="signup-name"
              class="ib-input"
              type="text"
              autocomplete="name"
              [attr.aria-invalid]="registerForm.controls.displayName.touched && registerForm.controls.displayName.invalid"
              formControlName="displayName" />
            @if (registerForm.controls.displayName.touched && registerForm.controls.displayName.invalid) {
              <p class="ib-auth-field-error" role="alert">{{ 'errors.fieldRequired' | transloco }}</p>
            }
          </div>

          <div class="ib-auth-field">
            <label for="signup-email">{{ 'auth.email' | transloco }}</label>
            <input
              id="signup-email"
              class="ib-input"
              type="email"
              autocomplete="email"
              [attr.aria-invalid]="registerForm.controls.email.touched && registerForm.controls.email.invalid"
              formControlName="email" />
            @if (registerForm.controls.email.touched && registerForm.controls.email.invalid) {
              <p class="ib-auth-field-error" role="alert">
                {{ (registerForm.controls.email.hasError('email') ? 'errors.invalidEmail' : 'errors.fieldRequired') | transloco }}
              </p>
            }
          </div>

          <div class="ib-auth-field">
            <label for="signup-phone">{{ 'auth.phone' | transloco }}</label>
            <input id="signup-phone" class="ib-input" type="tel" autocomplete="tel" formControlName="phone" />
          </div>

          <div class="ib-auth-field">
            <label for="signup-password">{{ 'auth.password' | transloco }}</label>
            <div class="ib-auth-password-wrap">
              <input
                id="signup-password"
                class="ib-input"
                [type]="showPassword() ? 'text' : 'password'"
                autocomplete="new-password"
                [attr.aria-invalid]="registerForm.controls.password.touched && registerForm.controls.password.invalid"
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
            @if (registerForm.controls.password.touched && registerForm.controls.password.invalid) {
              <p class="ib-auth-field-error" role="alert">
                {{
                  (registerForm.controls.password.hasError('minlength')
                    ? 'errors.passwordMinLength'
                    : 'errors.fieldRequired') | transloco
                }}
              </p>
            }
          </div>

          <button
            ibButton
            variant="primary"
            size="lg"
            type="submit"
            class="w-full"
            [disabled]="submitting()"
            [loading]="submitting()">
            {{ (submitting() ? 'app.loading' : 'auth.signUpButton') | transloco }}
          </button>
        </form>
      } @else {
        <header class="ib-auth-header">
          <h1>{{ 'auth.verifyTitle' | transloco }}</h1>
          <p>{{ 'auth.verifySubtitle' | transloco }}</p>
        </header>

        <form class="ib-auth-body" [formGroup]="verifyForm" (ngSubmit)="submitCode()">
          @if (infoMessage()) {
            <p class="ib-auth-alert ib-auth-alert--success" role="status">{{ infoMessage() }}</p>
          }

          @if (errorMessage()) {
            <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
          }

          <div class="ib-auth-field">
            <label for="signup-code">{{ 'auth.code' | transloco }}</label>
            <input
              id="signup-code"
              class="ib-input text-center font-mono text-lg font-semibold tracking-[0.35em]"
              type="text"
              inputmode="numeric"
              autocomplete="one-time-code"
              maxlength="6"
              formControlName="code" />
          </div>

          <button
            ibButton
            variant="primary"
            size="lg"
            type="submit"
            class="w-full"
            [disabled]="submitting()"
            [loading]="submitting()">
            {{ (submitting() ? 'app.loading' : 'auth.verifyButton') | transloco }}
          </button>

          <button
            ibButton
            variant="secondary"
            type="button"
            class="w-full"
            [disabled]="submitting()"
            (click)="resendCode()">
            {{ 'auth.resendCode' | transloco }}
          </button>
        </form>
      }

      <footer class="ib-auth-footer">
        <span>{{ 'auth.haveAccount' | transloco }}</span>
        <a routerLink="/sign-in" class="ib-auth-link">
          {{ 'auth.signInLink' | transloco }}
        </a>
      </footer>
    </app-auth-layout>
  `,
})
export class SignUpComponent {
  private readonly fb = inject(FormBuilder);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly transloco = inject(TranslocoService);

  protected readonly awaitingCode = signal(false);
  protected readonly submitting = signal(false);
  protected readonly showPassword = signal(false);
  protected readonly errorMessage = signal<string | null>(null);
  protected readonly infoMessage = signal<string | null>(null);
  private registeredEmail = '';

  protected readonly registerForm = this.fb.nonNullable.group({
    displayName: ['', [Validators.required, Validators.maxLength(160)]],
    email: ['', [Validators.required, Validators.email]],
    phone: [''],
    password: ['', [Validators.required, Validators.minLength(8)]],
  });

  protected readonly verifyForm = this.fb.nonNullable.group({
    code: ['', [Validators.required, Validators.pattern(/^\d{6}$/)]],
  });

  protected togglePassword(): void {
    this.showPassword.update((v) => !v);
  }

  protected async submitRegistration(): Promise<void> {
    if (this.registerForm.invalid || this.submitting()) {
      this.registerForm.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    const raw = this.registerForm.getRawValue();
    this.registeredEmail = raw.email.trim();

    try {
      const response = await this.auth.register({
        displayName: raw.displayName.trim(),
        email: this.registeredEmail,
        password: raw.password,
        phone: raw.phone.trim() || undefined,
      });
      this.infoMessage.set(response.message);
      this.awaitingCode.set(true);
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async submitCode(): Promise<void> {
    if (this.verifyForm.invalid || this.submitting()) {
      this.verifyForm.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);

    try {
      const session = await this.auth.verifyEmail(this.registeredEmail, this.verifyForm.getRawValue().code.trim());
      const target = session.activeWorkshop ? '/app/jobs' : '/workshop-setup';
      await this.router.navigateByUrl(target, { replaceUrl: true });
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async resendCode(): Promise<void> {
    if (this.submitting() || !this.registeredEmail) {
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      const resp = await this.auth.resendVerification(this.registeredEmail);
      this.infoMessage.set(resp.message);
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }
}

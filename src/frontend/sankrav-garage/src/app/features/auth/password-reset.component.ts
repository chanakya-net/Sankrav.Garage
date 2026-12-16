import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideEye, LucideEyeOff } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-password-reset',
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
        <h1>{{ 'auth.resetTitle' | transloco }}</h1>
        <p>{{ 'auth.resetSubtitle' | transloco }}</p>
      </header>

      @if (!codeSent()) {
        <form class="ib-auth-body" [formGroup]="requestForm" (ngSubmit)="requestCode()">
          @if (statusMessage()) {
            <p class="ib-auth-alert ib-auth-alert--success" role="status">{{ statusMessage() }}</p>
          }

          @if (errorMessage()) {
            <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
          }

          <div class="ib-auth-field">
            <label for="reset-email">{{ 'auth.email' | transloco }}</label>
            <input id="reset-email" class="ib-input" type="email" autocomplete="email" formControlName="email" />
          </div>

          <button
            ibButton
            variant="primary"
            size="lg"
            type="submit"
            class="w-full"
            [disabled]="submitting()"
            [loading]="submitting()">
            {{ (submitting() ? 'app.loading' : 'auth.sendResetCode') | transloco }}
          </button>
        </form>
      } @else {
        <form class="ib-auth-body" [formGroup]="confirmForm" (ngSubmit)="confirmReset()">
          @if (statusMessage()) {
            <p class="ib-auth-alert ib-auth-alert--success" role="status">{{ statusMessage() }}</p>
          }

          @if (errorMessage()) {
            <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
          }

          <div class="ib-auth-field">
            <label for="reset-code">{{ 'auth.code' | transloco }}</label>
            <input
              id="reset-code"
              class="ib-input text-center font-mono text-lg font-semibold tracking-[0.35em]"
              type="text"
              inputmode="numeric"
              autocomplete="one-time-code"
              maxlength="6"
              formControlName="code" />
          </div>

          <div class="ib-auth-field">
            <label for="reset-new-password">{{ 'auth.newPassword' | transloco }}</label>
            <div class="ib-auth-password-wrap">
              <input
                id="reset-new-password"
                class="ib-input"
                [type]="showPassword() ? 'text' : 'password'"
                autocomplete="new-password"
                formControlName="newPassword" />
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

          <button
            ibButton
            variant="primary"
            size="lg"
            type="submit"
            class="w-full"
            [disabled]="submitting()"
            [loading]="submitting()">
            {{ (submitting() ? 'app.loading' : 'auth.confirmReset') | transloco }}
          </button>
        </form>
      }

      <footer class="ib-auth-footer">
        <a routerLink="/sign-in" class="ib-auth-link">
          {{ 'auth.signInLink' | transloco }}
        </a>
      </footer>
    </app-auth-layout>
  `,
})
export class PasswordResetComponent {
  private readonly fb = inject(FormBuilder);
  private readonly auth = inject(AuthService);
  private readonly transloco = inject(TranslocoService);

  protected readonly codeSent = signal(false);
  protected readonly submitting = signal(false);
  protected readonly showPassword = signal(false);
  protected readonly statusMessage = signal<string | null>(null);
  protected readonly errorMessage = signal<string | null>(null);

  protected readonly requestForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
  });

  protected readonly confirmForm = this.fb.nonNullable.group({
    code: ['', [Validators.required, Validators.pattern(/^\d{6}$/)]],
    newPassword: ['', [Validators.required, Validators.minLength(8)]],
  });

  protected togglePassword(): void {
    this.showPassword.update((v) => !v);
  }

  protected async requestCode(): Promise<void> {
    if (this.requestForm.invalid || this.submitting()) {
      this.requestForm.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      await this.auth.requestPasswordReset(this.requestForm.getRawValue().email.trim());
      this.codeSent.set(true);
      this.statusMessage.set(this.transloco.translate('auth.resetSent'));
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async confirmReset(): Promise<void> {
    if (this.confirmForm.invalid || this.submitting()) {
      this.confirmForm.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    const { code, newPassword } = this.confirmForm.getRawValue();
    try {
      await this.auth.confirmPasswordReset(this.requestForm.getRawValue().email.trim(), code.trim(), newPassword);
      this.statusMessage.set(this.transloco.translate('auth.resetSuccess'));
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }
}

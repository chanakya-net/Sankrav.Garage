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
  templateUrl: './sign-up.component.html',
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
  });

  protected readonly verifyForm = this.fb.nonNullable.group({
    code: ['', [Validators.required, Validators.pattern(/^\d{6}$/)]],
    password: ['', [Validators.required, Validators.minLength(8)]],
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
      const raw = this.verifyForm.getRawValue();
      const session = await this.auth.verifyEmail(this.registeredEmail, raw.code.trim(), raw.password);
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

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
  templateUrl: './sign-in.component.html',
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

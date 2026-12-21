import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { firstValueFrom } from 'rxjs';
import { LucideLogOut } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemCode, extractProblemMessage } from '../../core/api/problem-error';
import { PortalLinkComponent } from '../auth/portal-link.component';
import { OwnerVerification } from '../auth/owner-verification';
import { discardSetup, readSetup, prepareSetup } from '../../core/auth/workshop-setup-draft';
import { AuthService } from '../../core/auth/auth.service';
import { LocalizationService } from '../../core/i18n/localization.service';
import { WorkshopService } from '../../core/workshops/workshop.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-workshop-setup',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [PortalLinkComponent, ReactiveFormsModule, TranslocoPipe, IbButtonDirective, LucideLogOut, AuthLayoutComponent],
  templateUrl: './workshop-setup.component.html',
})
export class WorkshopSetupComponent {
  private readonly fb = inject(FormBuilder);
  private readonly workshops = inject(WorkshopService);
  private readonly verification = inject(OwnerVerification);
  protected readonly auth = inject(AuthService);
  private readonly localization = inject(LocalizationService);
  private readonly router = inject(Router);
  private readonly transloco = inject(TranslocoService);

  protected readonly submitting = signal(false);
  protected readonly errorMessage = signal<string | null>(null);

  protected readonly form = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(200)]],
    phone: ['', [Validators.required, Validators.maxLength(32)]],
    address: ['', [Validators.required, Validators.maxLength(500)]],
  });

  constructor() {
    const user = this.auth.user();
    const draft = user && readSetup(user.id);
    if (draft) {
      this.form.patchValue(draft);
      const info = this.router.currentNavigation()?.extras.info as { createError?: string } | undefined;
      if (info?.createError) this.errorMessage.set(info.createError);
      else if (history.state?.interrupted) this.errorMessage.set(this.transloco.translate('auth.ownerRetry'));
    }
  }

  protected async submit(): Promise<void> {
    if (this.form.invalid || this.submitting()) {
      this.form.markAllAsTouched();
      return;
    }

    const session = this.auth.session();
    if (!session) return;
    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      const { name, phone, address } = this.form.getRawValue();
      const details = prepareSetup(session.user.id, {
        name: name.trim(), phone: phone.trim(), address: address.trim(), documentLanguage: this.localization.currentLanguage(),
      });
      if (session.ownerVerified) {
        try {
          await firstValueFrom(this.workshops.createWorkshop(details));
          discardSetup();
          await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
          return;
        } catch (error) {
          if (extractProblemCode(error) !== 'second-factor-needed') {
            this.errorMessage.set(extractProblemMessage(error, this.transloco));
            return;
          }
        }
      }
      if (this.auth.user()?.id === session.user.id) {
        await this.verification.begin(session.user.id, { kind: 'create', requestKey: details.requestKey });
      }
    } catch {
      this.errorMessage.set(this.transloco.translate('auth.ownerRetry'));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async signOut(): Promise<void> {
    await this.auth.signOut();
  }
}

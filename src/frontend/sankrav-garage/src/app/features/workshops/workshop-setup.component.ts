import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { firstValueFrom } from 'rxjs';
import { LucideLogOut } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemCode, extractProblemMessage } from '../../core/api/problem-error';
import { PortalLinkComponent } from '../auth/portal-link.component';
import { discardSetup, readSetup, saveSetup } from '../../core/auth/workshop-setup-draft';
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
  private readonly auth = inject(AuthService);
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
    if (draft) this.form.patchValue(draft);
  }

  protected async submit(): Promise<void> {
    if (this.form.invalid || this.submitting()) {
      this.form.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    const userId = this.auth.user()?.id;
    const { name, phone, address } = this.form.getRawValue();

    try {
      await firstValueFrom(
        this.workshops.createWorkshop({
          name: name.trim(),
          phone: phone.trim(),
          address: address.trim(),
          documentLanguage: this.localization.currentLanguage(),
        }),
      );
      discardSetup();
      await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
    } catch (err: unknown) {
      if (extractProblemCode(err) === 'second-factor-needed' && userId && this.auth.user()?.id === userId) {
        try {
          saveSetup(userId, { name, phone, address });
        } catch {
          this.errorMessage.set(this.transloco.translate('auth.unavailable'));
          return;
        }
        await this.router.navigateByUrl('/two-step');
        return;
      }
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async signOut(): Promise<void> {
    await this.auth.signOut();
  }
}

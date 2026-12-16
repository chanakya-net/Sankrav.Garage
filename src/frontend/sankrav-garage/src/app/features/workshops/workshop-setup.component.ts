import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideLogOut } from '@lucide/angular';
import { IbButtonDirective } from '@sankrav.garage/ui';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { LocalizationService } from '../../core/i18n/localization.service';
import { WorkshopService } from '../../core/workshops/workshop.service';
import { AuthLayoutComponent } from '../../shared/auth-layout.component';

@Component({
  selector: 'app-workshop-setup',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe, IbButtonDirective, LucideLogOut, AuthLayoutComponent],
  template: `
    <app-auth-layout [loading]="submitting()">
      <button
        auth-header-extra
        ibButton
        variant="secondary"
        size="sm"
        type="button"
        [attr.aria-label]="'app.signOut' | transloco"
        (click)="signOut()">
        <svg lucideLogOut [size]="15" aria-hidden="true"></svg>
        <span>{{ 'app.signOut' | transloco }}</span>
      </button>

      <header class="ib-auth-header">
        <h1>{{ 'workshop.setupTitle' | transloco }}</h1>
        <p>{{ 'workshop.setupSubtitle' | transloco }}</p>
      </header>

      <form class="ib-auth-body" [formGroup]="form" (ngSubmit)="submit()">
        @if (errorMessage()) {
          <p role="alert" class="ib-auth-alert ib-auth-alert--danger">{{ errorMessage() }}</p>
        }

        <div class="ib-auth-field">
          <label for="workshop-name">{{ 'workshop.name' | transloco }}</label>
          <input id="workshop-name" class="ib-input" type="text" formControlName="name" />
        </div>

        <div class="ib-auth-field">
          <label for="workshop-phone">{{ 'workshop.phone' | transloco }}</label>
          <input id="workshop-phone" class="ib-input" type="tel" autocomplete="tel" formControlName="phone" />
        </div>

        <div class="ib-auth-field">
          <label for="workshop-address">{{ 'workshop.address' | transloco }}</label>
          <textarea id="workshop-address" class="ib-textarea" formControlName="address"></textarea>
        </div>

        <button
          ibButton
          variant="primary"
          size="lg"
          type="submit"
          class="w-full"
          [disabled]="submitting()"
          [loading]="submitting()">
          {{ (submitting() ? 'app.loading' : 'workshop.createButton') | transloco }}
        </button>
      </form>
    </app-auth-layout>
  `,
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

  protected async submit(): Promise<void> {
    if (this.form.invalid || this.submitting()) {
      this.form.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);
    const { name, phone, address } = this.form.getRawValue();

    try {
      await this.workshops.createWorkshop({
        name: name.trim(),
        phone: phone.trim(),
        address: address.trim(),
        documentLanguage: this.localization.currentLanguage(),
      });
      await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.submitting.set(false);
    }
  }

  protected async signOut(): Promise<void> {
    await this.auth.signOut();
  }
}

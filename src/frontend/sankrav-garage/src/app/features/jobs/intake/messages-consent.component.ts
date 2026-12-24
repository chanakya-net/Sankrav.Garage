import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { type FormControl, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { AuthService } from '../../../core/auth/auth.service';

/** The customer's answer about WhatsApp messages, part of the new and the edit customer form. Saved with that form only. */
@Component({
  selector: 'app-messages-consent',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, TranslocoPipe],
  templateUrl: './messages-consent.component.html',
})
export class MessagesConsentComponent {
  private readonly auth = inject(AuthService);

  readonly control = input.required<FormControl<boolean>>();
  readonly inputId = input.required<string>();
  protected readonly workshop = computed(() => this.auth.activeWorkshop()?.name ?? '');
}

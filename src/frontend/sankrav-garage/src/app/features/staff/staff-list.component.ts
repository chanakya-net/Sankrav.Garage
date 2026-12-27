import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LucideUserPlus } from '@lucide/angular';
import {
  IbButtonDirective,
  IbCardComponent,
  IbConfirmService,
  IbErrorBannerComponent,
  IbPageHeaderComponent,
  IbSelectComponent,
  type IbSelectOption,
  IbTagComponent,
} from '@sankrav.garage/ui';
import type { WorkshopMemberDto, WorkshopRole } from '../../core/api/garage.contracts';
import { AgeingSettingComponent } from './ageing-setting.component';
import { DocumentSettingsComponent } from './document-settings.component';
import { WorkSettingsComponent } from './work-settings.component';
import { StaffStore } from './staff.store';

const STAFF_ROLES: readonly WorkshopRole[] = ['Owner', 'Manager', 'Adviser', 'Mechanic'];
type StaffTab = 'team' | 'invitations' | 'settings';

@Component({
  selector: 'app-staff-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    TranslocoPipe,
    IbButtonDirective,
    IbCardComponent,
    IbErrorBannerComponent,
    IbPageHeaderComponent,
    IbSelectComponent,
    IbTagComponent,
    LucideUserPlus,
    AgeingSettingComponent,
    DocumentSettingsComponent,
    WorkSettingsComponent,
  ],
  templateUrl: './staff-list.component.html',
  providers: [StaffStore],
})
export class StaffListComponent {
  private readonly fb = inject(FormBuilder);
  protected readonly store = inject(StaffStore);
  private readonly transloco = inject(TranslocoService);
  private readonly confirm = inject(IbConfirmService);

  protected readonly roleOptions = computed<readonly IbSelectOption<WorkshopRole>[]>(() =>
    STAFF_ROLES.map((role) => ({
      value: role,
      label: this.transloco.translate(`roles.${role}`),
    })),
  );
  protected readonly activeTab = signal<StaffTab>('team');
  protected readonly inviteOpen = signal(false);

  protected initials(name: string): string {
    const parts = name.trim().split(/\s+/).slice(0, 2);
    return parts.map((p) => p[0]?.toUpperCase() ?? '').join('') || '?';
  }

  protected readonly inviteForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    role: ['Mechanic' as WorkshopRole, [Validators.required]],
  });

  protected isSelf(memberId: string): boolean {
    return this.store.selfMemberId() === memberId;
  }

  protected onInviteRoleChange(role: WorkshopRole): void {
    this.inviteForm.controls.role.setValue(role);
  }

  protected changeRole(memberId: string, role: WorkshopRole): void {
    if (role) {
      this.store.changeRole({ memberId, role });
    }
  }

  protected async sendInvite(): Promise<void> {
    if (this.inviteForm.invalid) {
      this.inviteForm.markAllAsTouched();
      return;
    }
    const { email, role } = this.inviteForm.getRawValue();
    if (await this.store.invite(email, role)) {
      this.inviteForm.reset({ email: '', role: 'Mechanic' });
    }
  }

  protected async confirmRemoveMember(member: WorkshopMemberDto): Promise<void> {
    const confirmed = await this.confirm.confirm({
      title: this.transloco.translate('staff.confirmRemoveTitle'),
      message: this.transloco.translate('staff.confirmRemoveMessage', { name: member.displayName }),
      confirmLabel: this.transloco.translate('staff.confirmRemove'),
      cancelLabel: this.transloco.translate('staff.cancel'),
      tone: 'danger',
      closeLabel: this.transloco.translate('app.close'),
    });
    if (confirmed) {
      this.store.removeMember(member.memberId);
    }
  }
}

import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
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
  IbToastService,
} from '@sankrav.garage/ui';
import type { StaffInvitationDto, WorkshopMemberDto, WorkshopRole } from '../../core/api/garage.contracts';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { WorkshopService } from '../../core/workshops/workshop.service';

const STAFF_ROLES: readonly WorkshopRole[] = ['Owner', 'Manager', 'Adviser', 'Mechanic'];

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
  ],
  template: `
    <section class="grid gap-5">
      <ib-page-header [title]="'staff.title' | transloco">
        <ib-tag ibHeaderActions tone="neutral">
          {{ activeCount() }} {{ 'staff.statusActive' | transloco }} / {{ members().length }}
        </ib-tag>
      </ib-page-header>

      <ib-error-banner
        [message]="errorMessage()"
        [retryLabel]="'app.retry' | transloco"
        (retry)="loadAll()" />

      <ib-card [title]="'staff.inviteTitle' | transloco">
        <form
          class="grid gap-3 sm:grid-cols-[1fr_168px_auto] sm:items-end"
          [formGroup]="inviteForm"
          (ngSubmit)="sendInvite()">
          <div class="grid gap-1.5">
            <label class="text-xs font-semibold text-[var(--ib-ink-2)]" for="invite-email">
              {{ 'staff.inviteEmail' | transloco }}
            </label>
            <input
              id="invite-email"
              class="ib-input"
              type="email"
              autocomplete="email"
              [attr.aria-invalid]="inviteForm.controls.email.touched && inviteForm.controls.email.invalid"
              formControlName="email" />
          </div>

          <div class="grid gap-1.5">
            <label class="text-xs font-semibold text-[var(--ib-ink-2)]" for="invite-role">
              {{ 'staff.inviteRole' | transloco }}
            </label>
            <ib-select
              triggerId="invite-role"
              [options]="roleOptions()"
              [value]="inviteForm.controls.role.value"
              [ariaLabel]="'staff.inviteRole' | transloco"
              (valueChange)="onInviteRoleChange($event)" />
          </div>

          <button ibButton variant="primary" type="submit" [disabled]="busy()" [loading]="busy()">
            <svg lucideUserPlus [size]="16" aria-hidden="true"></svg>
            <span>{{ 'staff.inviteButton' | transloco }}</span>
          </button>
        </form>
      </ib-card>

      <ib-card [title]="'staff.membersHeading' | transloco">
        <ib-tag ibCardActions tone="neutral">{{ activeCount() }} / {{ members().length }}</ib-tag>

        @if (loading() && members().length === 0) {
          <div class="grid gap-3 py-2" aria-busy="true">
            <div class="h-12 rounded-[var(--ib-radius-md)] bg-[var(--ib-surface-2)]"></div>
            <div class="h-12 rounded-[var(--ib-radius-md)] bg-[var(--ib-surface-2)]"></div>
          </div>
        } @else if (members().length === 0) {
          <p class="py-4 text-sm text-[var(--ib-muted)]">{{ 'staff.emptyMembers' | transloco }}</p>
        } @else {
          <ul class="divide-y divide-[var(--ib-border)]">
            @for (member of members(); track member.memberId) {
              <li class="flex flex-col gap-3 py-3 first:pt-0 last:pb-0 sm:flex-row sm:items-center sm:justify-between">
                <div class="min-w-0">
                  <p class="truncate text-sm font-semibold text-[var(--ib-ink)]">{{ member.displayName }}</p>
                  <p class="truncate text-xs text-[var(--ib-muted)]">{{ member.email }}</p>
                </div>

                <div class="flex flex-wrap items-center gap-2 sm:shrink-0">
                  @if (member.status === 'Active') {
                    <ib-select
                      size="sm"
                      [options]="roleOptions()"
                      [value]="member.role"
                      [disabled]="busy()"
                      [ariaLabel]="('staff.inviteRole' | transloco) + ': ' + member.displayName"
                      (valueChange)="changeRole(member.memberId, $event)" />

                    <button
                      ibButton
                      variant="danger-soft"
                      size="sm"
                      type="button"
                      [disabled]="busy() || isSelf(member.memberId)"
                      (click)="confirmRemoveMember(member)">
                      {{ 'staff.removeButton' | transloco }}
                    </button>
                  } @else {
                    <ib-tag tone="neutral">{{ 'staff.statusRemoved' | transloco }}</ib-tag>
                  }
                </div>
              </li>
            }
          </ul>
        }
      </ib-card>

      @if (invitations().length > 0) {
        <ib-card [title]="'staff.pendingInvitations' | transloco">
          <ib-tag ibCardActions tone="neutral">{{ invitations().length }}</ib-tag>
          <ul class="divide-y divide-[var(--ib-border)]">
            @for (inv of invitations(); track inv.id) {
              <li class="flex flex-wrap items-center justify-between gap-2 py-2.5 first:pt-0 last:pb-0 text-sm">
                <span class="truncate text-[var(--ib-ink)]">{{ inv.email }}</span>
                <ib-tag tone="info">{{ ('roles.' + inv.role) | transloco }}</ib-tag>
              </li>
            }
          </ul>
        </ib-card>
      }
    </section>
  `,
})
export class StaffListComponent {
  private readonly fb = inject(FormBuilder);
  protected readonly auth = inject(AuthService);
  private readonly workshops = inject(WorkshopService);
  private readonly transloco = inject(TranslocoService);
  private readonly confirm = inject(IbConfirmService);
  private readonly toast = inject(IbToastService);

  protected readonly members = signal<readonly WorkshopMemberDto[]>([]);
  protected readonly invitations = signal<readonly StaffInvitationDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly busy = signal(false);
  protected readonly errorMessage = signal<string | null>(null);
  protected readonly activeCount = computed(
    () => this.members().filter((m) => m.status === 'Active').length,
  );
  protected readonly roleOptions = computed<readonly IbSelectOption<WorkshopRole>[]>(() =>
    STAFF_ROLES.map((role) => ({
      value: role,
      label: this.transloco.translate(`roles.${role}`),
    })),
  );

  protected readonly inviteForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    role: ['Mechanic' as WorkshopRole, [Validators.required]],
  });

  constructor() {
    effect(() => {
      const workshopId = this.auth.activeWorkshop()?.workshopId ?? null;
      untracked(() => {
        this.members.set([]);
        this.invitations.set([]);
        this.errorMessage.set(null);
        if (workshopId) {
          void this.loadAll();
        }
      });
    });
  }

  protected isSelf(memberId: string): boolean {
    return this.auth.activeWorkshop()?.memberId === memberId;
  }

  protected onInviteRoleChange(role: WorkshopRole): void {
    this.inviteForm.controls.role.setValue(role);
  }

  protected async loadAll(): Promise<void> {
    const workshopId = this.auth.activeWorkshop()?.workshopId;
    if (!workshopId) {
      return;
    }

    this.loading.set(true);
    this.busy.set(true);
    try {
      const [members, invitations] = await Promise.all([
        this.workshops.listMembers(workshopId),
        this.workshops.listInvitations(workshopId),
      ]);
      this.members.set(members);
      this.invitations.set(invitations.filter((inv) => !inv.acceptedAt && !inv.revokedAt));
      this.errorMessage.set(null);
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.loading.set(false);
      this.busy.set(false);
    }
  }

  protected async sendInvite(): Promise<void> {
    const workshopId = this.auth.activeWorkshop()?.workshopId;
    if (!workshopId || this.inviteForm.invalid || this.busy()) {
      this.inviteForm.markAllAsTouched();
      return;
    }

    this.busy.set(true);
    this.errorMessage.set(null);
    const { email, role } = this.inviteForm.getRawValue();

    try {
      await this.workshops.inviteStaff(workshopId, email.trim(), role);
      this.inviteForm.reset({ email: '', role: 'Mechanic' });
      this.toast.show('success', this.transloco.translate('staff.inviteSent'));
      await this.loadAll();
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.busy.set(false);
    }
  }

  protected async changeRole(memberId: string, role: WorkshopRole): Promise<void> {
    const workshopId = this.auth.activeWorkshop()?.workshopId;
    if (!workshopId || !role) {
      return;
    }

    this.busy.set(true);
    this.errorMessage.set(null);
    try {
      await this.workshops.changeMemberRole(workshopId, memberId, role);
      await this.loadAll();
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.busy.set(false);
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
      await this.removeMember(member.memberId);
    }
  }

  protected async removeMember(memberId: string): Promise<void> {
    const workshopId = this.auth.activeWorkshop()?.workshopId;
    if (!workshopId) {
      return;
    }

    this.busy.set(true);
    this.errorMessage.set(null);
    try {
      await this.workshops.removeMember(workshopId, memberId);
      await this.loadAll();
    } catch (err: unknown) {
      this.errorMessage.set(extractProblemMessage(err, this.transloco));
    } finally {
      this.busy.set(false);
    }
  }
}

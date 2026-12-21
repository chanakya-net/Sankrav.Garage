import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { extractProblemCode, extractProblemMessage } from '../../core/api/problem-error';
import { AuthStorage } from '../../core/auth/auth.storage';
import { AuthService } from '../../core/auth/auth.service';
import { isSharedPhone } from '../../core/auth/shared-phone';
import { discardSetup, readSetup } from '../../core/auth/workshop-setup-draft';
import { WorkshopService } from '../../core/workshops/workshop.service';
import { IdentityNavigation, type OwnerAction, type OwnerAttempt } from './identity-navigation';

const ATTEMPT_MS = 5 * 60_000;

/** A guided sign-in and its operation use the same single-use tab binding. A draft alone cannot start a write. */
@Injectable({ providedIn: 'root' })
export class OwnerVerification {
  private readonly transloco = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  private readonly storage = inject(AuthStorage);
  private readonly identity = inject(IdentityNavigation);
  private readonly router = inject(Router);
  private readonly workshops = inject(WorkshopService);

  async begin(userId: string, action: OwnerAction, remember = this.auth.session()?.rememberMe ?? false): Promise<void> {
    const shared = isSharedPhone();
    const previousFamily = this.auth.session()?.familyId;
    const owner = { userId, action, previousFamily, expires: Date.now() + ATTEMPT_MS, shared };
    const url = await this.identity.start({ mode: 'web', shared, owner, remember });
    if (this.identity.pendingOwner()?.userId !== userId || isSharedPhone() !== shared ||
        previousFamily !== this.auth.session()?.familyId) {
      throw new Error('Verification superseded');
    }
    location.assign(url);
  }

  async originalSession(owner: OwnerAttempt): Promise<boolean> {
    if (owner.shared !== isSharedPhone()) return false;
    if (!owner.previousFamily) return true;
    const current = this.auth.session() ?? await this.storage.loadRememberedSession();
    return current?.user.id === owner.userId && current.familyId === owner.previousFamily;
  }

  async select(workshopId: string, joined = false): Promise<boolean> {
    const session = this.auth.session();
    const workshop = session?.workshops.find((item) => item.workshopId === workshopId);
    if (!session || !workshop) return false;
    const action = { kind: 'select' as const, workshopId, memberId: workshop.memberId, joined };
    try {
      if (workshop.role === 'Owner' && !session.ownerVerified) {
        await this.begin(session.user.id, action);
        return false;
      }
      const refreshed = await this.auth.refresh(workshopId);
      if (refreshed?.activeWorkshop?.workshopId === workshopId && refreshed.activeWorkshop.memberId === workshop.memberId) {
        return this.selected(session.user.id, joined);
      }
      if (!this.auth.session()) await this.router.navigateByUrl('/sign-in', { replaceUrl: true });
    } catch (error) {
      if (extractProblemCode(error) !== 'second-factor-needed') throw error;
      await this.begin(session.user.id, action);
    }
    return false;
  }

  private async selected(userId: string, joined: boolean): Promise<boolean> {
    if (this.auth.user()?.id !== userId) return false;
    if (!joined) await this.router.navigateByUrl('/app/jobs', { replaceUrl: true });
    return true;
  }

  private verifiedSession(owner: OwnerAttempt) {
    const session = this.auth.session();
    if (!session?.ownerVerified || session.user.id !== owner.userId || owner.expires <= Date.now() ||
        owner.shared !== isSharedPhone()) throw new Error('Verification expired');
    return session;
  }

  async resume(owner: OwnerAttempt): Promise<void> {
    const session = this.verifiedSession(owner);
    const action = owner.action;
    if (action.kind === 'create') {
      if (session.workshops.length || session.activeWorkshop) {
        discardSetup();
        await this.router.navigateByUrl('/choose-workshop', { replaceUrl: true });
        return;
      }
      if (!await this.resumeCreation(owner.userId, action.requestKey)) return;
    } else if (action.kind === 'select') {
      await this.resumeSelection(action.workshopId, action.memberId);
      if (action.joined) return;
    }
    if (this.auth.user()?.id !== owner.userId) throw new Error('Account changed');
    if (action.kind === 'sign-in' && action.joined) return;
    const fallback = this.auth.workshops().length ? '/choose-workshop' : '/workshop-setup';
    await this.router.navigateByUrl(this.auth.activeWorkshop() ? '/app/jobs' : fallback, { replaceUrl: true });
  }

  private async resumeCreation(userId: string, requestKey: string): Promise<boolean> {
    const draft = readSetup(userId);
    if (!draft || draft.requestKey !== requestKey) throw new Error('Draft changed');
    try {
      await firstValueFrom(this.workshops.createWorkshop(draft));
      discardSetup();
      return true;
    } catch (error) {
      if (!(error instanceof HttpErrorResponse) || this.auth.user()?.id !== userId) throw error;
      const message = error.status === 503 ? this.transloco.translate('auth.unavailable')
        : extractProblemMessage(error, this.transloco);
      await this.router.navigateByUrl('/workshop-setup', { replaceUrl: true, info: { createError: message } });
      return false;
    }
  }

  private async resumeSelection(workshopId: string, memberId: string): Promise<void> {
    const unchanged = this.auth.workshops().some((w) =>
      w.workshopId === workshopId && w.memberId === memberId && w.role === 'Owner',
    );
    if (!unchanged) throw new Error('Membership changed');
    if (this.auth.activeWorkshopId() !== workshopId) await this.auth.refresh(workshopId);
    const opened = this.auth.activeWorkshop();
    if (!opened || opened.workshopId !== workshopId || opened.memberId !== memberId || opened.role !== 'Owner') {
      throw new Error('Selection unavailable');
    }
  }

  async interrupted(owner: OwnerAttempt): Promise<boolean> {
    if (owner.action.kind === 'select') {
      if (!this.auth.session()) await this.auth.bootstrapSession();
      if (this.auth.user()?.id !== owner.userId) return false;
      if (this.auth.activeWorkshop()) {
        return this.router.navigateByUrl('/app/jobs', { replaceUrl: true, info: { switchCancelled: true } });
      }
      const destination = this.auth.workshops().length ? '/choose-workshop' : '/workshop-setup';
      return this.router.navigateByUrl(destination, { replaceUrl: true });
    }
    if (owner.action.kind !== 'create' || !readSetup(owner.userId)) return false;
    return this.router.navigateByUrl('/workshop-setup', { replaceUrl: true, state: { interrupted: true } });
  }
}

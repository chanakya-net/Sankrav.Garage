import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TimeoutError, firstValueFrom, timeout } from 'rxjs';
import type {
  AuthSessionResponse,
  StaffUserDto,
  WorkshopSummaryDto,
} from '../api/garage.contracts';
import { finishIntakePhotos } from '../outbox/intake-photos';
import { clearAllIntakeDrafts } from '../jobs/intake-draft.storage';
import { AuthStorage, type StoredAuthSession } from './auth.storage';
import { isExpired, isSameDevice } from './session-record';
import { RefreshCoordinator } from './refresh-coordinator.service';
import { readSetup, saveSetup } from './workshop-setup-draft';
import { SignOutQueue } from './sign-out-queue';
import { clearSharedData, isSharedPhone } from './shared-phone';
import { extractProblemCode } from '../api/problem-error';

/** source 'worker': new tokens from the service worker's background refresh. */
type SessionBroadcastMessage =
  | { readonly type: 'SESSION_UPDATED'; readonly session: StoredAuthSession; readonly source?: 'worker' }
  | { readonly type: 'SESSION_CLEARED' };

const CLOCK_SKEW_BUFFER_MS = 30_000;
const PROACTIVE_REFRESH_LEAD_MS = 60_000;
const REFRESH_TIMEOUT_MS = 12_000;
const BROADCAST_CHANNEL_NAME = 'sankrav-garage.auth.session';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly storage = inject(AuthStorage);
  private readonly coordinator = inject(RefreshCoordinator);
  private readonly destroyRef = inject(DestroyRef);

  private readonly sessionSignal = signal<StoredAuthSession | null>(this.storage.loadSession());
  private readonly channel = createBroadcastChannel();
  private refreshInFlight: Promise<StoredAuthSession | null> | null = null;
  private bootstrapInFlight: Promise<boolean> | null = null;
  private proactiveTimerId: ReturnType<typeof setTimeout> | null = null;

  private readonly signOutQueue = inject(SignOutQueue);
  readonly signOutNotice = this.signOutQueue.notice.asReadonly();
  readonly paused = signal(false);
  private failures = 0;
  private epoch = 0;
  private clearing = Promise.resolve();
  private retryOnResume = false;

  readonly session = this.sessionSignal.asReadonly();
  readonly user = computed<StaffUserDto | null>(() => this.sessionSignal()?.user ?? null);
  readonly activeWorkshop = computed<WorkshopSummaryDto | null>(() => this.sessionSignal()?.activeWorkshop ?? null);
  /** Changes only when the person moves to another workshop, not when tokens refresh. */
  readonly activeWorkshopId = computed<string | null>(() => this.sessionSignal()?.activeWorkshop?.workshopId ?? null);
  readonly workshops = computed<readonly WorkshopSummaryDto[]>(() => this.sessionSignal()?.workshops ?? []);
  readonly isAuthenticated = computed<boolean>(() => {
    const current = this.sessionSignal();
    return current !== null && !isExpired(current.expiresAt, CLOCK_SKEW_BUFFER_MS);
  });
  readonly isOwner = computed<boolean>(() => this.sessionSignal()?.activeWorkshop?.role === 'Owner');

  constructor() {
    this.storage.clearLastEmail();
    this.scheduleProactiveRefresh(this.sessionSignal());
    if (this.channel) {
      const listener = (event: MessageEvent<SessionBroadcastMessage>) => this.handleBroadcast(event.data);
      this.channel.addEventListener('message', listener);
      this.destroyRef.onDestroy(() => {
        this.channel?.removeEventListener('message', listener);
        this.channel?.close();
      });
    }
    this.destroyRef.onDestroy(() => this.cancelProactiveRefresh());
  }

  getAccessToken(): string | null {
    return this.sessionSignal()?.accessToken ?? null;
  }

  hasRefreshToken(): boolean {
    const current = this.sessionSignal();
    return !!current?.refreshToken && !isExpired(current.refreshTokenExpiresAt);
  }

  async acceptSession(session: AuthSessionResponse, remember: boolean): Promise<void> {
    const shared = isSharedPhone();
    const draft = readSetup(session.user.id);
    if (shared) {
      this.clearLocalState();
      await this.clearing;
      if (draft) saveSetup(session.user.id, draft);
    }
    this.signOutQueue.signedIn();
    await this.installSession(this.storage.toStoredSession(session, !shared && remember), true);
  }

  applySession(session: AuthSessionResponse, rememberMe?: boolean): void {
    const keep = !isSharedPhone() && (rememberMe ?? this.sessionSignal()?.rememberMe ?? true);
    const stored = this.storage.toStoredSession(session, keep);
    void this.installSession(stored, true);
  }

  clearLocalState(broadcast = true): void {
    this.cancelProactiveRefresh();
    this.epoch++;
    this.retryOnResume = false;
    this.paused.set(false);
    this.sessionSignal.set(null);
    const cleanup = [this.storage.clearSession(), isSharedPhone() ? clearSharedData() : finishIntakePhotos(null)];
    this.clearing = Promise.allSettled(cleanup).then(() => undefined);
    this.storage.clearLastEmail();
    clearAllIntakeDrafts();
    try {
      globalThis.sessionStorage?.clear();
    } catch {
      // Ignore storage access errors in restricted browsers.
    }
    if (broadcast) {
      this.postBroadcast({ type: 'SESSION_CLEARED' });
    }
  }

  // A timed-out recovery screen may outlive the weak session used to reach it. Retain only
  // the same person's tab draft for explicit retry. Signing out still drops everything.
  private clearExpired(): void {
    const user = this.user();
    const draft = user && readSetup(user.id);
    this.clearLocalState();
    if (user && draft && !isSharedPhone()) saveSetup(user.id, draft);
  }

  async bootstrapSession(): Promise<boolean> {
    if (this.bootstrapInFlight) {
      return this.bootstrapInFlight;
    }

    if (this.paused()) {
      this.retryOnResume = true;
      return false;
    }
    const current = this.sessionSignal() ?? (await this.restoreRemembered());
    if (!current) {
      // Nobody is signed in here any more (the tab-only session ended with the browser, or storage was cleared):
      // the staff-browser marker must not outlive the session it stood for.
      this.storage.forgetStaffBrowser();
      return false;
    }

    if (!isExpired(current.expiresAt, CLOCK_SKEW_BUFFER_MS)) {
      this.scheduleProactiveRefresh(current);
      return true;
    }

    if (isExpired(current.refreshTokenExpiresAt)) {
      this.clearExpired();
      return false;
    }

    const run = this.refresh()
      .then((refreshed) => {
        this.retryOnResume = this.paused();
        return refreshed !== null;
      })
      .finally(() => {
        this.bootstrapInFlight = null;
      });
    this.bootstrapInFlight = run;
    return run;
  }

  /** Retry with backoff after a 503. The refresh is also the recovery probe for failed writes. */
  pause(error: HttpErrorResponse | TimeoutError, count = ++this.failures): number {
    const hint = error instanceof HttpErrorResponse ? Number(error.headers.get('Retry-After')) || 0 : 0;
    const delay = 1000 * Math.max(Math.min(300, hint), Math.min(60, 2 ** Math.min(count, 6)));
    if (!this.paused() || this.proactiveTimerId === null) {
      this.paused.set(true);
      this.cancelProactiveRefresh();
      this.proactiveTimerId = setTimeout(() => {
        this.proactiveTimerId = null;
        void this.refresh().then(() => {
          if (!this.session()) {
            void this.router.navigateByUrl('/sign-in', { replaceUrl: true });
          } else if (this.retryOnResume && !this.paused()) {
            this.retryOnResume = false;
            void this.router.navigateByUrl(this.activeWorkshop() ? '/app/jobs' : '/workshop-setup', { replaceUrl: true });
          }
        });
      }, delay);
    }
    return delay;
  }

  async refresh(workshopId?: string): Promise<StoredAuthSession | null> {
    if (!workshopId && this.refreshInFlight) {
      return this.refreshInFlight;
    }

    const presented = this.sessionSignal();
    if (!presented?.refreshToken || isExpired(presented.refreshTokenExpiresAt)) {
      this.clearExpired();
      return null;
    }

    const work = this.coordinator
      .runExclusive(presented.user.id, () => this.rotateSession(presented, workshopId))
      .finally(() => {
        if (!workshopId) {
          this.refreshInFlight = null;
        }
      });

    if (!workshopId) {
      this.refreshInFlight = work;
    }
    return work;
  }

  async signOut(): Promise<void> {
    const session = this.sessionSignal();
    this.clearLocalState(true);
    if (session?.signOutToken) this.signOutQueue.enqueue(session.signOutToken);
    await this.clearing;
    await this.router.navigateByUrl('/sign-in', { replaceUrl: true });
    if (session?.signOutToken) {
      await this.signOutQueue.flush();
    } else if (session?.refreshToken) {
      await firstValueFrom(this.http.post('/api/auth/sign-out', { refreshToken: session.refreshToken })).catch(() => null);
    }
  }

  private async rotateSession(
    presented: StoredAuthSession,
    workshopId?: string,
  ): Promise<StoredAuthSession | null> {
    const current = this.sessionSignal();
    if (!current) {
      return null;
    }
    if (!isSameDevice(current, presented)) {
      return current;
    }

    // The service worker may have refreshed while the app was closed; its tokens are in IndexedDB.
    const remembered = presented.rememberMe ? await this.storage.loadRememberedSession() : null;
    if (this.sessionSignal() !== current) return this.sessionSignal();
    const successor = findSuccessor(presented, [current, this.storage.loadSession(), remembered]);
    if (!workshopId && successor) {
      if (successor !== current) {
        await this.installSession(successor, false);
      }
      return successor;
    }

    const tokenSource = successor ?? current;
    try {
      const response = await firstValueFrom(
        this.http
          .post<AuthSessionResponse>('/api/auth/refresh', {
            refreshToken: tokenSource.refreshToken,
            workshopId,
          })
          .pipe(timeout({ first: REFRESH_TIMEOUT_MS })),
      );
      const now = this.sessionSignal();
      if (!now) {
        return null;
      }
      if (!isSameDevice(now, presented)) {
        return now;
      }
      const next = this.storage.toStoredSession(response, presented.rememberMe);
      // Written before the refresh lock is released, so the service worker never presents the old token.
      await this.installSession(next, true);
      return next;
    } catch (error: unknown) {
      const now = this.sessionSignal();
      if (now && !isSameDevice(now, presented)) {
        return now;
      }
      if (now) this.onRefreshFailure(error, workshopId);
      return null;
    }
  }

  private onRefreshFailure(error: unknown, workshopId?: string): void {
    if ((error instanceof HttpErrorResponse && (error.status >= 500 || (this.paused() && error.status === 0))) ||
        (this.paused() && error instanceof TimeoutError)) {
      this.pause(error);
    } else if (extractProblemCode(error) === 'second-factor-needed') {
      if (workshopId) throw error;
      void this.router.navigateByUrl('/two-step');
    } else if (!isTransientNetworkError(error)) {
      this.clearExpired();
      void this.router.navigateByUrl('/sign-in', { replaceUrl: true });
    }
  }

  private installSession(session: StoredAuthSession, broadcast: boolean): Promise<void> {
    this.failures = 0;
    this.paused.set(false);
    this.sessionSignal.set(session);
    const saved = this.storage.saveSession(session);
    this.scheduleProactiveRefresh(session);
    if (broadcast && !isSharedPhone()) {
      this.postBroadcast({ type: 'SESSION_UPDATED', session });
    }
    return saved;
  }

  /** The "remember me" session is in IndexedDB, which has no synchronous read. */
  private async restoreRemembered(): Promise<StoredAuthSession | null> {
    const epoch = this.epoch;
    if (isSharedPhone()) return null;
    const remembered = await this.storage.loadRememberedSession();
    // Someone signed in or out while IndexedDB was being read: theirs wins.
    if (epoch !== this.epoch || !remembered || this.sessionSignal() !== null) {
      return this.sessionSignal();
    }
    if (isExpired(remembered.refreshTokenExpiresAt)) {
      await this.storage.clearSession();
      return null;
    }
    this.sessionSignal.set(remembered);
    return remembered;
  }

  private scheduleProactiveRefresh(session: StoredAuthSession | null): void {
    this.cancelProactiveRefresh();
    if (!session) {
      return;
    }
    const expiresAt = Date.parse(session.expiresAt);
    if (Number.isNaN(expiresAt)) {
      return;
    }
    const delay = expiresAt - PROACTIVE_REFRESH_LEAD_MS - Date.now();
    if (delay <= 0) {
      return;
    }
    this.proactiveTimerId = setTimeout(() => {
      this.proactiveTimerId = null;
      void this.refresh().then((refreshed) => {
        if (!refreshed && this.sessionSignal() === null) {
          void this.router.navigateByUrl('/sign-in', { replaceUrl: true });
        }
      });
    }, delay);
  }

  private cancelProactiveRefresh(): void {
    if (this.proactiveTimerId !== null) {
      clearTimeout(this.proactiveTimerId);
      this.proactiveTimerId = null;
    }
  }

  private handleBroadcast(message: SessionBroadcastMessage): void {
    if (message.type === 'SESSION_UPDATED') {
      if (isSharedPhone()) return;
      readSetup(message.session.user.id);
      const current = this.sessionSignal();
      // The service worker only refreshes; it must never sign this tab in or switch its person.
      if (message.source === 'worker' && (!current || !isSameDevice(current, message.session))) {
        return;
      }
      this.paused.set(false);
      this.sessionSignal.set(message.session);
      if (message.source !== 'worker') {
        void this.storage.saveSession(message.session);
      }
      this.scheduleProactiveRefresh(message.session);
    } else if (message.type === 'SESSION_CLEARED') {
      const wasSignedIn = this.sessionSignal() !== null;
      this.clearLocalState(false);
      if (wasSignedIn) {
        void this.router.navigateByUrl('/sign-in', { replaceUrl: true });
      }
    }
  }

  private postBroadcast(message: SessionBroadcastMessage): void {
    try {
      this.channel?.postMessage(message);
    } catch {
      // Ignore closed channel errors during teardown.
    }
  }
}



function findSuccessor(
  presented: StoredAuthSession,
  candidates: readonly (StoredAuthSession | null)[],
): StoredAuthSession | null {
  return (
    candidates.find(
      (candidate): candidate is StoredAuthSession =>
        candidate !== null &&
        isSameDevice(candidate, presented) &&
        candidate.refreshToken !== presented.refreshToken &&
        !isExpired(candidate.refreshTokenExpiresAt) &&
        Date.parse(candidate.refreshTokenExpiresAt) >= Date.parse(presented.refreshTokenExpiresAt),
    ) ?? null
  );
}

function isTransientNetworkError(error: unknown): boolean {
  return (error instanceof HttpErrorResponse && error.status === 0) || error instanceof TimeoutError;
}

function createBroadcastChannel(): BroadcastChannel | null {
  try {
    return typeof BroadcastChannel === 'function' ? new BroadcastChannel(BROADCAST_CHANNEL_NAME) : null;
  } catch {
    return null;
  }
}

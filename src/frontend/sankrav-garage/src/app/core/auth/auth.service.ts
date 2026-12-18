import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TimeoutError, firstValueFrom, timeout } from 'rxjs';
import type {
  AuthSessionResponse,
  GenericAuthAcceptedResponse,
  StaffUserDto,
  WorkshopSummaryDto,
} from '../api/garage.contracts';
import { finishIntakePhotos } from '../outbox/intake-photos';
import { clearAllIntakeDrafts } from '../jobs/intake-draft.storage';
import { AuthStorage, type StoredAuthSession } from './auth.storage';
import { isExpired, isSameDevice } from './session-record';
import { RefreshCoordinator } from './refresh-coordinator.service';

export interface RegisterPayload {
  readonly displayName: string;
  readonly email: string;
  readonly phone?: string;
}

export interface AcceptInvitationPayload {
  readonly token: string;
  readonly displayName?: string;
  readonly password?: string;
}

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

  getLastRememberedEmail(): string {
    return this.storage.getLastEmail();
  }

  applySession(session: AuthSessionResponse, rememberMe?: boolean): void {
    const keep = rememberMe ?? this.sessionSignal()?.rememberMe ?? true;
    const stored = this.storage.toStoredSession(session, keep);
    void this.installSession(stored, true);
  }

  clearLocalState(broadcast = true): void {
    this.cancelProactiveRefresh();
    this.sessionSignal.set(null);
    void this.storage.clearSession();
    this.storage.clearLastEmail();
    clearAllIntakeDrafts();
    void finishIntakePhotos(null).catch(() => undefined);
    try {
      globalThis.sessionStorage?.clear();
    } catch {
      // Ignore storage access errors in restricted browsers.
    }
    if (broadcast) {
      this.postBroadcast({ type: 'SESSION_CLEARED' });
    }
  }

  async bootstrapSession(): Promise<boolean> {
    if (this.bootstrapInFlight) {
      return this.bootstrapInFlight;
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
      this.clearLocalState();
      return false;
    }

    const run = this.refresh()
      .then((refreshed) => refreshed !== null)
      .finally(() => {
        this.bootstrapInFlight = null;
      });
    this.bootstrapInFlight = run;
    return run;
  }

  async register(payload: RegisterPayload): Promise<GenericAuthAcceptedResponse> {
    return firstValueFrom(this.http.post<GenericAuthAcceptedResponse>('/api/auth/register', payload));
  }

  async resendVerification(email: string): Promise<GenericAuthAcceptedResponse> {
    return firstValueFrom(this.http.post<GenericAuthAcceptedResponse>('/api/auth/resend-verification', { email }));
  }

  async verifyEmail(email: string, code: string, password: string): Promise<AuthSessionResponse> {
    const response = await firstValueFrom(
      this.http.post<AuthSessionResponse>('/api/auth/verify-email', { email, code, password }),
    );
    this.applySession(response, false);
    return response;
  }

  async signIn(
    email: string,
    password: string,
    workshopId?: string,
    rememberMe = false,
  ): Promise<AuthSessionResponse> {
    const trimmed = email.trim();
    const response = await firstValueFrom(
      this.http.post<AuthSessionResponse>('/api/auth/sign-in', { email: trimmed, password, workshopId }),
    );
    this.applySession(response, rememberMe);
    if (rememberMe) {
      this.storage.saveLastEmail(trimmed);
    } else {
      this.storage.clearLastEmail();
    }
    return response;
  }

  async refresh(workshopId?: string): Promise<StoredAuthSession | null> {
    if (!workshopId && this.refreshInFlight) {
      return this.refreshInFlight;
    }

    const presented = this.sessionSignal();
    if (!presented?.refreshToken || isExpired(presented.refreshTokenExpiresAt)) {
      this.clearLocalState();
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

  async requestPasswordReset(email: string): Promise<GenericAuthAcceptedResponse> {
    return firstValueFrom(this.http.post<GenericAuthAcceptedResponse>('/api/auth/password-reset', { email }));
  }

  async confirmPasswordReset(email: string, code: string, newPassword: string): Promise<void> {
    await firstValueFrom(this.http.post('/api/auth/password-reset/confirm', { email, code, newPassword }));
  }

  async acceptInvitation(payload: AcceptInvitationPayload): Promise<AuthSessionResponse> {
    const response = await firstValueFrom(
      this.http.post<AuthSessionResponse>('/api/invitations/accept', payload),
    );
    this.applySession(response, false);
    return response;
  }

  async signOut(): Promise<void> {
    const refreshToken = this.sessionSignal()?.refreshToken;
    // Shared-phone rule: clear screen, storage, and open tabs immediately before network call.
    this.clearLocalState(true);
    await this.router.navigateByUrl('/sign-in', { replaceUrl: true });

    if (refreshToken) {
      try {
        await firstValueFrom(this.http.post('/api/auth/sign-out', { refreshToken }));
      } catch {
        // Session already cleared locally; server token will expire or fail live check.
      }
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
      if (!isTransientNetworkError(error)) {
        this.clearLocalState(true);
      }
      return null;
    }
  }

  private installSession(session: StoredAuthSession, broadcast: boolean): Promise<void> {
    this.sessionSignal.set(session);
    const saved = this.storage.saveSession(session);
    this.scheduleProactiveRefresh(session);
    if (broadcast) {
      this.postBroadcast({ type: 'SESSION_UPDATED', session });
    }
    return saved;
  }

  /** The "remember me" session is in IndexedDB, which has no synchronous read. */
  private async restoreRemembered(): Promise<StoredAuthSession | null> {
    const remembered = await this.storage.loadRememberedSession();
    // Someone signed in or out while IndexedDB was being read: theirs wins.
    if (!remembered || this.sessionSignal() !== null) {
      return this.sessionSignal();
    }
    if (isExpired(remembered.refreshTokenExpiresAt)) {
      void this.storage.clearSession();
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
      const current = this.sessionSignal();
      // The service worker only refreshes; it must never sign this tab in or switch its person.
      if (message.source === 'worker' && (!current || !isSameDevice(current, message.session))) {
        return;
      }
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

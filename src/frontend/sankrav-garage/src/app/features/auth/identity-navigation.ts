import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { SignOutQueue } from '../../core/auth/sign-out-queue';
import type { AuthSessionResponse } from '../../core/api/garage.contracts';

interface Bootstrap {
  csrf: string;
  accountPortal: string;
}

export type Refusal = 'unavailable' | 'access-denied' | 'email-needed' | 'second-factor-needed' | 'restart' | 'wrong-tab';
export interface Joined {
  userId: string;
  workshopId: string;
}

export type OwnerAction =
  | { kind: 'create'; requestKey: string }
  | { kind: 'select'; workshopId: string; memberId: string; joined?: boolean }
  | { kind: 'sign-in'; joined?: Joined };

export interface OwnerAttempt {
  previousFamily?: string;
  action: OwnerAction;
  userId: string;
  expires: number;
  shared: boolean;
}

type Result =
  | ({ outcome: 'joined' } & Joined)
  | { outcome: Refusal; userId?: string }
  | { outcome: 'app-return'; returnUrl: string }
  | { outcome: 'signed-in'; session: AuthSessionResponse };
type Mode = 'web' | 'app' | 'join';
interface Attempt {
  owner?: OwnerAttempt;
  joined?: Joined;
  tabSecret: string;
  mode: Mode;
  remember: boolean;
}
export interface StartOptions {
  owner?: OwnerAttempt;
  joined?: Joined;
  mode: Mode;
  entry?: string | null;
  shared: boolean;
  forceFresh?: boolean;
  remember?: boolean;
}

const KEY = 'garage.identity.attempt';
const BASE = '/api/identity/';
const RANDOM = /^[A-Za-z0-9_-]{43}$/;

export function safeNavigation(value: string, portal: string): string {
  const url = new URL(value);
  if (url.protocol !== 'https:' || url.origin !== new URL(portal).origin || url.username || url.password) {
    throw new Error('Unexpected origin');
  }
  return url.href;
}

export function appLink(value: string): string {
  const url = new URL(safeNavigation(value, location.origin));
  if (!/^\/app-return\/[a-z]{1,31}$/.test(url.pathname) || url.search || !RANDOM.test(url.hash.slice(1))) {
    throw new Error('Invalid return link');
  }
  return url.href;
}

function validEntry(mode: Mode, value?: string | null): boolean {
  if (mode === 'app') return RANDOM.test(value ?? '');
  return mode !== 'join' || /^[A-Za-z0-9_-]{1,1024}$/.test(value ?? '');
}

interface AppBinding {
  forceFresh: boolean;
  sharedDevice: boolean;
  requireMfa?: boolean;
}

function requestFlags(options: StartOptions, bind: AppBinding | null, afterSignOut: boolean) {
  const sharedDevice = options.shared || !!bind?.sharedDevice;
  const forceFresh = afterSignOut || !!options.forceFresh || sharedDevice || !!bind?.forceFresh;
  const requireMfa = options.owner || bind?.requireMfa ? true : undefined;
  return { sharedDevice, forceFresh, requireMfa };
}

function encode(bytes: Uint8Array): string {
  return btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
}

@Injectable({ providedIn: 'root' })
export class IdentityNavigation {
  private readonly signOuts = inject(SignOutQueue);
  private readonly http = inject(HttpClient);

  async bootstrap(): Promise<Bootstrap> {
    const result = await firstValueFrom(this.http.get<Bootstrap>(BASE + 'bootstrap', { cache: 'no-store', redirect: 'error' }));
    safeNavigation(result.accountPortal, result.accountPortal);
    return result;
  }

  async start(options: StartOptions): Promise<string> {
    this.discard();
    const { mode, entry, shared } = options;
    if (!validEntry(mode, entry)) {
      throw new Error('Invalid entry');
    }
    const afterSignOut = await this.signOuts.beforeLogin();
    const { csrf, accountPortal } = await this.bootstrap();
    const bind = mode === 'app'
      ? await this.post<AppBinding>('app/bind', { attempt: entry }, csrf)
      : null;
    const tabSecret = encode(crypto.getRandomValues(new Uint8Array(32)));
    const tabDigest = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(tabSecret))));
    const remember = !shared && !!options.remember;
    sessionStorage.setItem(KEY, JSON.stringify({ tabSecret, mode, remember, joined: options.joined, owner: options.owner }));
    try {
      // An invitation is bound to the session which has just proved the invited address.
      const returnPage = mode === 'app' ? '/app-return' : '/app';
      const body = mode === 'join' ? { tabDigest, handoff: entry } : {
        tabDigest, returnPage, ...requestFlags(options, bind, afterSignOut),
      };
      const path = mode === 'join' ? 'invitation' : 'start';
      const { navigationUrl } = await this.post<{ navigationUrl: string }>(path, body, csrf, mode === 'join' && shared);
      return safeNavigation(navigationUrl, accountPortal);
    } catch (error) {
      this.discard();
      throw error;
    }
  }

  async complete(): Promise<{ result: Result; remember: boolean; mode: Mode; joined?: Joined }> {
    const value = sessionStorage.getItem(KEY);
    this.discard();
    if (!value) {
      return { result: { outcome: 'wrong-tab' }, remember: false, mode: 'web' };
    }
    const { tabSecret, mode, remember, joined } = JSON.parse(value) as Attempt;
    const { csrf } = await this.bootstrap();
    const result = await this.post<Result>('complete', { tabSecret }, csrf);
    if ((mode === 'app' && result.outcome === 'signed-in') || (mode !== 'app' && result.outcome === 'app-return')) {
      throw new Error('Unexpected channel');
    }
    if (mode !== 'join' && result.outcome === 'joined') throw new Error('Unexpected invitation');
    return { result, remember, mode, joined };
  }

  pendingOwner(): OwnerAttempt | null {
    try {
      const attempt = JSON.parse(sessionStorage.getItem(KEY) ?? 'null') as Attempt | null;
      return attempt?.mode === 'web' ? attempt.owner ?? null : null;
    } catch {
      return null;
    }
  }

  pendingMode(): Mode {
    try {
      const mode = JSON.parse(sessionStorage.getItem(KEY) ?? 'null')?.mode;
      if (mode === 'join' || mode === 'app') return mode;
    } catch {
      // Invalid or unavailable session storage is handled by the completion path.
    }
    return 'web';
  }

  discard(): void {
    sessionStorage.removeItem(KEY);
  }

  private post<T>(path: string, body: object, csrf: string, sharedInvite = false): Promise<T> {
    const headers: Record<string, string> = { 'X-CSRF': csrf };
    if (sharedInvite) headers['X-Garage-Shared-Device'] = 'true';
    return firstValueFrom(this.http.post<T>(BASE + path, body, {
      headers, cache: 'no-store', redirect: 'error',
    }));
  }
}

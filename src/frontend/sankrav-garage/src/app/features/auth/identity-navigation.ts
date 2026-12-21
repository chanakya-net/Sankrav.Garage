import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { AuthSessionResponse } from '../../core/api/garage.contracts';

interface Bootstrap {
  csrf: string;
  accountPortal: string;
}

export type Refusal = 'unavailable' | 'access-denied' | 'email-needed' | 'second-factor-needed' | 'restart' | 'wrong-tab';
type Result =
  | { outcome: Refusal }
  | { outcome: 'app-return'; returnUrl: string }
  | { outcome: 'signed-in'; session: AuthSessionResponse };
type Mode = 'web' | 'app' | 'join';
interface Attempt {
  tabSecret: string;
  mode: Mode;
  remember: boolean;
}
export interface StartOptions {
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

function encode(bytes: Uint8Array): string {
  return btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replaceAll('=', '');
}

@Injectable({ providedIn: 'root' })
export class IdentityNavigation {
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
    const { csrf, accountPortal } = await this.bootstrap();
    const bind = mode === 'app' ? await this.post<{ forceFresh: boolean }>('app/bind', { attempt: entry }, csrf) : null;
    const tabSecret = encode(crypto.getRandomValues(new Uint8Array(32)));
    const tabDigest = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(tabSecret))));
    const remember = !shared && !!options.remember;
    sessionStorage.setItem(KEY, JSON.stringify({ tabSecret, mode, remember }));
    try {
      // An invitation is bound to the session which has just proved the invited address.
      const sharedDevice = shared || !!bind?.forceFresh;
      const forceFresh = !!options.forceFresh || sharedDevice;
      const returnPage = mode === 'app' ? '/app-return' : '/app';
      const body = mode === 'join' ? { tabDigest, handoff: entry } : { tabDigest, returnPage, forceFresh, sharedDevice };
      const path = mode === 'join' ? 'invitation' : 'start';
      const { navigationUrl } = await this.post<{ navigationUrl: string }>(path, body, csrf);
      return safeNavigation(navigationUrl, accountPortal);
    } catch (error) {
      this.discard();
      throw error;
    }
  }

  async complete(): Promise<{ result: Result; remember: boolean; mode: Mode }> {
    const value = sessionStorage.getItem(KEY);
    this.discard();
    if (!value) {
      return { result: { outcome: 'wrong-tab' }, remember: false, mode: 'web' };
    }
    const { tabSecret, mode, remember } = JSON.parse(value) as Attempt;
    const { csrf } = await this.bootstrap();
    const result = await this.post<Result>('complete', { tabSecret }, csrf);
    if ((mode === 'app' && result.outcome === 'signed-in') || (mode !== 'app' && result.outcome === 'app-return')) {
      throw new Error('Unexpected channel');
    }
    return { result, remember, mode };
  }

  discard(): void {
    sessionStorage.removeItem(KEY);
  }

  private post<T>(path: string, body: object, csrf: string): Promise<T> {
    return firstValueFrom(this.http.post<T>(BASE + path, body, {
      headers: { 'X-CSRF': csrf }, cache: 'no-store', redirect: 'error',
    }));
  }
}

import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from './auth.service';
import { AuthStorage } from './auth.storage';
import { toStoredSession } from './session-record';
import { STAFF_MARKER_COOKIE, clearStaffBrowserMarker, markStaffBrowser } from './staff-browser-marker';
import { SESSION } from '../../features/jobs/jobs.testing';

const ONE_YEAR = `Max-Age=${365 * 24 * 60 * 60}`;

function recordCookies(): string[] {
  const written: string[] = [];
  vi.spyOn(Document.prototype, 'cookie', 'set').mockImplementation((value: string) => {
    written.push(value);
  });
  return written;
}

describe('staff browser marker', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    clearStaffBrowserMarker();
  });

  it('is set when staff sign in and removed at once on sign-out', () => {
    markStaffBrowser(true);
    expect(document.cookie).toContain(`${STAFF_MARKER_COOKIE}=1`);

    clearStaffBrowserMarker();
    expect(document.cookie).not.toContain(STAFF_MARKER_COOKIE);
  });

  it('is SameSite=Lax so it reaches the approval page opened from an email link', () => {
    const written = recordCookies();

    markStaffBrowser(true);
    markStaffBrowser(false);
    clearStaffBrowserMarker();

    expect(written).toHaveLength(3);
    for (const cookie of written) {
      expect(cookie).toContain('SameSite=Lax');
      expect(cookie).not.toContain('SameSite=Strict');
      expect(cookie).toContain('Path=/');
    }
  });

  it('lasts a year for a remembered sign-in and only until the browser closes otherwise', () => {
    const written = recordCookies();

    markStaffBrowser(true);
    markStaffBrowser(false);

    expect(written[0]).toContain(ONE_YEAR);
    expect(written[1]).toContain(`${STAFF_MARKER_COOKIE}=1`);
    expect(written[1]).not.toContain('Max-Age');
    expect(written[1]).not.toContain('Expires');
  });
});

describe('staff browser marker kept by AuthStorage and AuthService', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    clearStaffBrowserMarker();
    sessionStorage.clear();
    localStorage.clear();
  });

  it('writes a session cookie for a sign-in without "remember me"', async () => {
    const written = recordCookies();
    await new AuthStorage().saveSession(toStoredSession(SESSION, false));
    const marker = written.find((c) => c.startsWith(`${STAFF_MARKER_COOKIE}=1`));
    expect(marker).toBeDefined();
    expect(marker).not.toContain('Max-Age');
  });

  it('writes a one-year cookie for a remembered sign-in', async () => {
    const written = recordCookies();
    await new AuthStorage().saveSession(toStoredSession(SESSION, true));
    expect(written.find((c) => c.startsWith(`${STAFF_MARKER_COOKIE}=1`))).toContain(ONE_YEAR);
  });

  it('clears a marker left behind when the app starts and finds no session', async () => {
    markStaffBrowser(true);
    expect(document.cookie).toContain(STAFF_MARKER_COOKIE);
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });

    expect(await TestBed.inject(AuthService).bootstrapSession()).toBe(false);
    expect(document.cookie).not.toContain(STAFF_MARKER_COOKIE);
  });
});

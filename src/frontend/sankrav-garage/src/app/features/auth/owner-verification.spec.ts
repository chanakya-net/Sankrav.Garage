import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TranslocoService } from '@jsverse/transloco';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { prepareSetup, readSetup } from '../../core/auth/workshop-setup-draft';
import { setSharedPhone } from '../../core/auth/shared-phone';
import type { OwnerAttempt } from './identity-navigation';
import { OwnerVerification } from './owner-verification';

const details = { name: 'Garage', address: 'Avenue', phone: '123', documentLanguage: 'en-IN' };

describe('Pending Owner work belongs to one verified person and one attempt', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: TranslocoService, useValue: {} },
    ] });
  });

  it('uses the same key on a retry but never replays an old operation on edited details', () => {
    const original = prepareSetup('u', details);
    expect(prepareSetup('u', details).requestKey).toBe(original.requestKey);
    expect(prepareSetup('u', { ...details, name: 'Changed' }).requestKey).not.toBe(original.requestKey);
    expect(readSetup('x')).toBeNull();
    expect(readSetup('u')).toBeNull();
  });

  it('won’t post an expired, weak or superseded attempt and preserves a matching draft for manual retry', async () => {
    const http = TestBed.inject(HttpTestingController);
    const auth = TestBed.inject(AuthService);
    const verification = TestBed.inject(OwnerVerification);
    const session = {
      accessToken: 'token', refreshToken: 'refresh', expiresAt: new Date(Date.now() + 600_000).toISOString(),
      user: { id: 'u', displayName: 'Asha', email: null, phone: null, emailVerified: true },
      activeWorkshop: null, workshops: [],
    };
    const { requestKey } = prepareSetup('u', details);
    const owner: OwnerAttempt = {
      action: { kind: 'create', requestKey }, userId: 'u', shared: false, expires: Date.now() + 60_000,
    };
    auth.applySession({ ...session, ownerVerified: false }, false);
    await expect(verification.resume(owner)).rejects.toThrow();
    auth.applySession({ ...session, ownerVerified: true }, false);
    await expect(verification.resume({ ...owner, expires: Date.now() - 1 })).rejects.toThrow();
    expect(readSetup('u')?.requestKey).toBe(requestKey);
    prepareSetup('u', { ...details, name: 'Changed' });
    await expect(verification.resume(owner)).rejects.toThrow();
    setSharedPhone(true);
    expect(readSetup('u')).toBeNull();
    http.verify();
  });
});

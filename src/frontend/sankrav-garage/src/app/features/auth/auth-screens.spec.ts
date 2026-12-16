import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { TranslocoTestingModule } from '@jsverse/transloco';
import type { AuthSessionResponse } from '../../core/api/garage.contracts';
import { AcceptInvitationComponent } from './accept-invitation.component';
import { PasswordResetComponent } from './password-reset.component';
import { SignInComponent } from './sign-in.component';
import { SignUpComponent } from './sign-up.component';

const EN = {
  app: { name: 'Sankrav Garage', languageLabel: 'Language', signOut: 'Sign out' },
  auth: {
    signInTitle: 'Sign in',
    signUpTitle: 'Sign up',
    verifyTitle: 'Verify',
    resetTitle: 'Reset',
    acceptTitle: 'Accept',
    resetSent: 'Reset sent',
    resetSuccess: 'Reset ok',
  },
  errors: {
    generic: 'Generic error',
    invalidCredentials: 'Invalid creds',
    codes: {
      Invitation_InvalidOrExpired: 'Localized expired invite',
      Invitation_SignInRequired: 'Localized sign in required',
    },
  },
};

const OWNER_SESSION: AuthSessionResponse = {
  accessToken: 'jwt-1',
  refreshToken: 'ref-1',
  expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
  refreshTokenExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
  sessionId: 's1',
  user: { id: 'u1', displayName: 'Asha', email: 'asha@g.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
  workshops: [{ workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' }],
};

function setup(queryParams: Record<string, string> = {}): { http: HttpTestingController; router: Router } {
  localStorage.clear();
  sessionStorage.clear();
  TestBed.configureTestingModule({
    imports: [
      TranslocoTestingModule.forRoot({
        langs: { 'en-IN': EN },
        translocoConfig: { availableLangs: ['en-IN'], defaultLang: 'en-IN' },
      }),
    ],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(queryParams) } } },
    ],
  });
  return { http: TestBed.inject(HttpTestingController), router: TestBed.inject(Router) };
}

describe('SignInComponent & SignUpComponent', () => {
  it('handles SignIn success and 401/problem errors', async () => {
    const { http, router } = setup();
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const fixture = TestBed.createComponent(SignInComponent);
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      form: { setValue: (v: { email: string; password: string; rememberMe: boolean }) => void };
      showPassword: () => boolean;
      togglePassword: () => void;
      submit: () => Promise<void>;
      errorMessage: () => string | null;
    };
    comp.togglePassword();
    expect(comp.showPassword()).toBe(true);

    comp.form.setValue({ email: 'asha@g.in', password: 'Wrong', rememberMe: true });
    const pErr = comp.submit();
    http.expectOne('/api/auth/sign-in').flush({}, { status: 401, statusText: 'Unauthorized' });
    await pErr;
    fixture.detectChanges();
    expect(comp.errorMessage()).toBe('Invalid creds');

    comp.form.setValue({ email: 'asha@g.in', password: 'Password123!', rememberMe: true });
    const pOk = comp.submit();
    http.expectOne('/api/auth/sign-in').flush(OWNER_SESSION);
    await pOk;
    expect(navSpy).toHaveBeenCalledWith('/app/jobs', { replaceUrl: true });
    http.verify();
  });

  it('completes SignUp registration, resend, verification, and error display', async () => {
    const { http, router } = setup();
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const fixture = TestBed.createComponent(SignUpComponent);
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      registerForm: { setValue: (v: Record<string, string>) => void };
      verifyForm: { setValue: (v: { code: string; password: string }) => void };
      togglePassword: () => void;
      submitRegistration: () => Promise<void>;
      resendCode: () => Promise<void>;
      submitCode: () => Promise<void>;
      errorMessage: () => string | null;
    };
    comp.togglePassword();

    comp.registerForm.setValue({ displayName: 'Asha', email: 'asha@g.in', phone: '' });
    const p1 = comp.submitRegistration();
    http.expectOne('/api/auth/register').flush({ message: 'Code sent' });
    await p1;
    fixture.detectChanges();

    const pResend = comp.resendCode();
    http.expectOne('/api/auth/resend-verification').flush({ message: 'Resent' });
    await pResend;

    comp.verifyForm.setValue({ code: '000000', password: 'Password123!' });
    const pBad = comp.submitCode();
    http.expectOne('/api/auth/verify-email').flush({ title: 'Bad code' }, { status: 400, statusText: 'Bad Request' });
    await pBad;
    fixture.detectChanges();
    expect(comp.errorMessage()).toBe('Bad code');

    comp.verifyForm.setValue({ code: '123456', password: 'Password123!' });
    const pOk = comp.submitCode();
    http.expectOne('/api/auth/verify-email').flush({ ...OWNER_SESSION, activeWorkshop: null, workshops: [] });
    await pOk;
    expect(navSpy).toHaveBeenCalledWith('/workshop-setup', { replaceUrl: true });
    http.verify();
  });
});

describe('PasswordResetComponent & AcceptInvitationComponent', () => {
  it('handles PasswordReset request, confirm, and errors', async () => {
    const { http } = setup();
    const fixture = TestBed.createComponent(PasswordResetComponent);
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      requestForm: { setValue: (v: { email: string }) => void };
      confirmForm: { setValue: (v: { code: string; newPassword: string }) => void };
      requestCode: () => Promise<void>;
      confirmReset: () => Promise<void>;
      errorMessage: () => string | null;
    };

    comp.requestForm.setValue({ email: 'asha@g.in' });
    const p1 = comp.requestCode();
    http.expectOne('/api/auth/password-reset').flush({ message: 'sent' });
    await p1;
    fixture.detectChanges();

    comp.confirmForm.setValue({ code: '123456', newPassword: 'NewPassword123!' });
    const pErr = comp.confirmReset();
    http.expectOne('/api/auth/password-reset/confirm').flush({ title: 'Expired' }, { status: 400, statusText: 'Bad' });
    await pErr;
    fixture.detectChanges();
    expect(comp.errorMessage()).toBe('Expired');

    const p2 = comp.confirmReset();
    http.expectOne('/api/auth/password-reset/confirm').flush(null);
    await p2;
    http.verify();
  });

  it('handles AcceptInvitation success and expired error', async () => {
    const { http, router } = setup({ token: 'invite-tok-1' });
    const navSpy = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const fixture = TestBed.createComponent(AcceptInvitationComponent);
    fixture.detectChanges();
    const comp = fixture.componentInstance as unknown as {
      form: { setValue: (v: { displayName: string; password: string }) => void };
      submit: () => Promise<void>;
      errorMessage: () => string | null;
    };

    comp.form.setValue({ displayName: 'Ravi', password: 'Password123!' });
    const pSignInReq = comp.submit();
    http
      .expectOne('/api/invitations/accept')
      .flush({ code: 'Invitation.SignInRequired', title: 'Raw English' }, { status: 401, statusText: 'Unauthorized' });
    await pSignInReq;
    fixture.detectChanges();
    expect(comp.errorMessage()).toBe('Localized sign in required');

    const pErr = comp.submit();
    http
      .expectOne('/api/invitations/accept')
      .flush({ code: 'Invitation.InvalidOrExpired', title: 'Expired invite' }, { status: 409, statusText: 'Conflict' });
    await pErr;
    fixture.detectChanges();
    expect(comp.errorMessage()).toBe('Localized expired invite');

    const pOk = comp.submit();
    http.expectOne('/api/invitations/accept').flush(OWNER_SESSION);
    await pOk;
    expect(navSpy).toHaveBeenCalledWith('/app/jobs', { replaceUrl: true });
    http.verify();
  });
});

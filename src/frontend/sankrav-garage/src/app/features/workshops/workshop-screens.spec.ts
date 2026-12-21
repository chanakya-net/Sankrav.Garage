import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { TranslocoTestingModule } from '@jsverse/transloco';
import { IB_THEME_APP_ID, IbConfirmService } from '@sankrav.garage/ui';
import type { AuthSessionResponse, WorkshopDto, WorkshopMemberDto } from '../../core/api/garage.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { LocalizationService } from '../../core/i18n/localization.service';
import { LanguageSwitcherComponent } from '../../shared/language-switcher.component';
import { AgeingSettingComponent } from '../staff/ageing-setting.component';
import { JobBookComponent } from '../jobs/job-book.component';
import { AppShellComponent } from '../shell/app-shell.component';
import { StaffListComponent } from '../staff/staff-list.component';
import { StaffStore } from '../staff/staff.store';
import { WorkshopSetupComponent } from './workshop-setup.component';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

const EN = {
  app: { name: 'Sankrav Garage', languageLabel: 'Language', signOut: 'Sign out', close: 'Close' },
  nav: { jobs: 'Job book', staff: 'Staff', switchWorkshop: 'Workshop' },
  roles: { Owner: 'Owner', Manager: 'Manager', Adviser: 'Adviser', Mechanic: 'Mechanic' },
  theme: { appearance: 'Appearance', mode: 'Theme', palette: 'Palette', light: 'Light', dark: 'Dark', system: 'System', cycle: 'Theme' },
  workshop: { setupTitle: 'Set up your workshop' },
  jobs: { title: 'Job book', emptyTitle: 'No open jobs yet', activeRole: 'Signed in as' },
  staff: {
    title: 'Workshop staff',
    inviteSent: 'Invitation created.',
    confirmRemoveTitle: 'Remove?',
    confirmRemoveMessage: 'Confirm',
    confirmRemove: 'Confirm remove',
    cancel: 'Cancel',
  },
  errors: { generic: 'Error' },
};

const OWNER_SESSION: AuthSessionResponse = {
  ownerVerified: true,
  accessToken: 'jwt-1',
  refreshToken: 'ref-1',
  expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
  refreshTokenExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
  sessionId: 's1',
  user: { id: 'u1', displayName: 'Asha', email: 'asha@g.in', phone: null, emailVerified: true },
  activeWorkshop: { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
  workshops: [
    { workshopId: 'w1', name: 'Apex Motors', role: 'Owner', memberId: 'm1' },
    { workshopId: 'w2', name: 'Metro Auto', role: 'Manager', memberId: 'm9' },
  ],
};

const SAMPLE_MEMBER: WorkshopMemberDto = {
  memberId: 'm2',
  staffUserId: 'u2',
  displayName: 'Ravi',
  email: 'ravi@g.in',
  phone: null,
  role: 'Mechanic',
  status: 'Active',
  createdAt: '2026-12-16T00:00:00Z',
  removedAt: null,
};

function setup(extraProviders: unknown[] = []): { http: HttpTestingController; auth: AuthService; router: Router } {
  localStorage.clear();
  sessionStorage.clear();
  TestBed.configureTestingModule({
    imports: [
      TranslocoTestingModule.forRoot({
        langs: { 'en-IN': EN },
        translocoConfig: { availableLangs: ['en-IN', 'hi-IN'], defaultLang: 'en-IN' },
      }),
    ],
    providers: [
      { provide: IB_THEME_APP_ID, useValue: 'garage' },
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      ...(extraProviders as never[]),
    ],
  });
  const auth = TestBed.inject(AuthService);
  auth.applySession(OWNER_SESSION);
  return { http: TestBed.inject(HttpTestingController), auth, router: TestBed.inject(Router) };
}

describe('WorkshopSetup, AppShell, JobBook, and LanguageSwitcher', () => {
  it('submits WorkshopSetup and switches workshop or language in shell', async () => {
    const { http, router } = setup();
    vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    const setupFixture = TestBed.createComponent(WorkshopSetupComponent);
    setupFixture.detectChanges();
    const setupComp = setupFixture.componentInstance as unknown as {
      form: { setValue: (v: Record<string, string>) => void };
      submit: () => Promise<void>;
    };
    setupComp.form.setValue({ name: 'Apex Motors', phone: '9999999999', address: 'Main Rd' });
    const pWs = setupComp.submit();
    (await vi.waitFor(() => http.expectOne('/api/workshops'))).flush({ workshop: { id: 'w1' }, session: OWNER_SESSION });
    await pWs;

    const shellFixture = TestBed.createComponent(AppShellComponent);
    shellFixture.detectChanges();
    expect(shellFixture.nativeElement.textContent).toContain('Apex Motors');
    const shellComp = shellFixture.componentInstance as unknown as {
      toggleMobileMenu: () => void;
      mobileMenuOpen: () => boolean;
      onSelectWorkshop: (id: string) => Promise<void>;
      signOut: () => Promise<void>;
    };
    shellComp.toggleMobileMenu();
    shellFixture.detectChanges();
    expect(shellComp.mobileMenuOpen()).toBe(true);
    const pSwitch = shellComp.onSelectWorkshop('w2');
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/auth/refresh'))).flush(OWNER_SESSION);
    await pSwitch;
    expect(shellComp.mobileMenuOpen()).toBe(false);

    const jobFixture = TestBed.createComponent(JobBookComponent);
    jobFixture.detectChanges();
    const bookReq = http.expectOne((req) => req.url === '/api/jobs');
    expect(bookReq.request.params.get('status')).toBe('Open,InProgress,WorkComplete');
    bookReq.flush({ timeZone: 'Asia/Kolkata', ageingAfterDays: 7, jobs: [] });
    await new Promise((r) => setTimeout(r, 0));
    jobFixture.detectChanges();
    expect(jobFixture.nativeElement.textContent).toContain('No open jobs yet');

    const langSpy = vi.spyOn(TestBed.inject(LocalizationService), 'setLanguage').mockResolvedValue();
    const langFixture = TestBed.createComponent(LanguageSwitcherComponent);
    langFixture.detectChanges();
    const langComp = langFixture.componentInstance as unknown as { onSelect: (value: string) => void };
    langComp.onSelect('hi-IN');
    expect(langSpy).toHaveBeenCalledWith('hi-IN');

    const pOut = shellComp.signOut();
    await Promise.resolve();
    (await vi.waitFor(() => http.expectOne('/api/auth/sign-out'))).flush(null);
    await pOut;
    // The shell's alerts bell asks once on start.
    http.match('/api/alerts').forEach((req) => req.flush({ unreadCount: 0, alerts: [] }));
    http.verify();
  });
});

const SAMPLE_WORKSHOP: WorkshopDto = {
  id: 'w1',
  name: 'Sree Durga Motors',
  phone: '+91 98470 00000',
  address: 'Kochi',
  timeZone: 'Asia/Kolkata',
  documentLanguage: 'en-IN',
  jobAgeingDays: 7,
  createdAt: '2026-12-16T00:00:00Z',
};

const SAMPLE_DOC_SETTINGS = {
  linkDefaultDays: 30,
  deleteAfterDeliveryDefault: true,
  deleteAfterDeliveryDays: 7,
};

describe('AgeingSettingComponent', () => {
  it('sends the whole profile with the new number of days', async () => {
    const { http } = setup([StaffStore]);
    const fixture = TestBed.createComponent(AgeingSettingComponent);
    fixture.detectChanges();
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush([SAMPLE_MEMBER]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush([]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1'))).flush(SAMPLE_WORKSHOP);
    (await vi.waitFor(() => http.expectOne('/api/workshop/document-settings'))).flush(SAMPLE_DOC_SETTINGS);
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();

    const comp = fixture.componentInstance as unknown as {
      days: { setValue: (v: number) => void; markAsDirty: () => void };
      save: () => void;
    };
    const control = comp.days as unknown as { setValue: (v: number) => void; valid: boolean };
    control.setValue(3.5);
    expect(control.valid).toBe(false);
    comp.days.setValue(10);
    comp.days.markAsDirty();
    const saving = comp.save();
    const req = (await vi.waitFor(() => http.expectOne('/api/workshops/w1')));
    expect(req.request.method).toBe('PATCH');
    expect(req.request.body).toMatchObject({ name: 'Sree Durga Motors', timeZone: 'Asia/Kolkata', jobAgeingDays: 10 });
    req.flush({ ...SAMPLE_WORKSHOP, jobAgeingDays: 10 });
    expect(TestBed.inject(StaffStore).workshop()?.jobAgeingDays).toBe(10);
    void saving;
    http.verify();
  });
});

describe('StaffListComponent', () => {
  it('loads members, invites staff, changes role, and confirms member removal', async () => {
    const { http } = setup();
    const confirmSpy = vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockResolvedValue(true);
    const fixture = TestBed.createComponent(StaffListComponent);
    fixture.detectChanges();
    const removedMember: WorkshopMemberDto = {
      ...SAMPLE_MEMBER,
      memberId: 'm3',
      displayName: 'Old Staff',
      status: 'Removed',
      removedAt: '2026-12-16T01:00:00Z',
    };
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush([SAMPLE_MEMBER, removedMember]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush([
      {
        id: 'i1',
        workshopId: 'w1',
        maskedEmail: 'p***@g.in', deliveryState: 'queued',
        role: 'Adviser',
        expiresAt: '2026-12-23T00:00:00Z',
        acceptedAt: null,
        revokedAt: null,
        createdAt: '2026-12-16T00:00:00Z',
      },
    ]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1'))).flush(SAMPLE_WORKSHOP);
    (await vi.waitFor(() => http.expectOne('/api/workshop/document-settings'))).flush(SAMPLE_DOC_SETTINGS);
    (await vi.waitFor(() => http.expectOne('/api/workshop/work-settings'))).flush({ approvalLinkDays: 7, hidePricesFromMechanics: false });
    (await vi.waitFor(() => http.expectOne('/api/favourites'))).flush([]);
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Ravi');
    expect(fixture.nativeElement.textContent).toContain('p***@g.in');

    const comp = fixture.componentInstance as unknown as {
      inviteForm: { setValue: (v: { email: string; role: string }) => void };
      onInviteRoleChange: (r: string) => void;
      sendInvite: () => Promise<void>;
      changeRole: (id: string, role: string) => Promise<void>;
      confirmRemoveMember: (m: WorkshopMemberDto) => Promise<void>;
    };

    comp.onInviteRoleChange('Adviser');
    comp.inviteForm.setValue({ email: 'meera@g.in', role: 'Adviser' });
    const pInv = comp.sendInvite();
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush({ id: 'i1', email: 'meera@g.in', role: 'Adviser' });
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush([SAMPLE_MEMBER]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush([]);
    await pInv;

    const pRole = comp.changeRole('m2', 'Adviser');
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members/m2'))).flush({ ...SAMPLE_MEMBER, role: 'Adviser' });
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush([{ ...SAMPLE_MEMBER, role: 'Adviser' }]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush([]);
    await pRole;

    const pDel = comp.confirmRemoveMember(SAMPLE_MEMBER);
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members/m2'))).flush(null);
    await new Promise((r) => setTimeout(r, 0));
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/members'))).flush([]);
    (await vi.waitFor(() => http.expectOne('/api/workshops/w1/invitations'))).flush([]);
    await pDel;
    expect(confirmSpy).toHaveBeenCalledOnce();
    http.verify();
  });
});

import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import {
  EMPTY_INTAKE_FORM,
  type IntakeDraft,
  clearAllIntakeDrafts,
  intakeDraftKey,
  isDraftEmpty,
  loadIntakeDraft,
  removeIntakeDraft,
  saveIntakeDraft,
} from './intake-draft.storage';
import { intakeFromForm, isOdometerBelowLastVisit, parseOdometer } from './job-presentation';

const DRAFT: IntakeDraft = {
  customer: { id: 'c1', name: 'Ravi', phone: '98470', email: null, createdAt: '2026-12-01T00:00:00Z', vehicles: [] },
  vehicle: { id: 'v1', customerId: 'c1', registrationNumber: 'KL07AB1234', makeModel: null, lastOdometerKm: 42000 },
  form: { ...EMPTY_INTAKE_FORM, complaint: 'Brake noise', fuelLevel: 3 },
  requestKey: 'key-1',
  savedAt: '2026-12-16T10:00:00Z',
};

describe('Intake drafts on the phone', () => {
  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
  });

  it('scopes drafts to one person in one workshop', () => {
    saveIntakeDraft('u1', 'w1', DRAFT);
    expect(intakeDraftKey('u1', 'w1')).not.toBe(intakeDraftKey('u1', 'w2'));
    expect(loadIntakeDraft('u1', 'w1')?.requestKey).toBe('key-1');
    expect(loadIntakeDraft('u1', 'w2')).toBeNull();
    expect(loadIntakeDraft('u2', 'w1')).toBeNull();
    removeIntakeDraft('u1', 'w1');
    expect(loadIntakeDraft('u1', 'w1')).toBeNull();
  });

  it('drops unreadable drafts and fills missing form fields', () => {
    localStorage.setItem(intakeDraftKey('u1', 'w1'), '{broken');
    expect(loadIntakeDraft('u1', 'w1')).toBeNull();
    expect(localStorage.getItem(intakeDraftKey('u1', 'w1'))).toBeNull();
    localStorage.setItem(intakeDraftKey('u1', 'w1'), JSON.stringify({ form: { complaint: 'x' } }));
    const partial = loadIntakeDraft('u1', 'w1');
    expect(partial?.form.odometerKm).toBe('');
    expect(partial?.requestKey).toBeNull();
  });

  it('clears every intake draft but nothing else', () => {
    saveIntakeDraft('u1', 'w1', DRAFT);
    saveIntakeDraft('u2', 'w9', DRAFT);
    localStorage.setItem('sg.language', 'ml-IN');
    clearAllIntakeDrafts();
    expect(loadIntakeDraft('u1', 'w1')).toBeNull();
    expect(loadIntakeDraft('u2', 'w9')).toBeNull();
    expect(localStorage.getItem('sg.language')).toBe('ml-IN');
  });

  it('shared phone: sign-out clears intake drafts synchronously before the network call', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const auth = TestBed.inject(AuthService);
    const http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    auth.applySession(
      {
        accessToken: 'jwt',
        refreshToken: 'ref',
        expiresAt: new Date(Date.now() + 600_000).toISOString(),
        refreshTokenExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
        user: { id: 'u1', displayName: 'Asha', email: 'a@g.in', phone: null, emailVerified: true },
        activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Adviser', memberId: 'm1' },
        workshops: [],
      },
      true,
    );
    saveIntakeDraft('u1', 'w1', DRAFT);

    const signOut = auth.signOut();
    expect(loadIntakeDraft('u1', 'w1')).toBeNull();
    http.expectNone('/api/auth/sign-out');
    await Promise.resolve();
    http.expectOne('/api/auth/sign-out').flush(null);
    await signOut;
    http.verify();
  });

  it('treats only customer and vehicle as required and converts blanks to null', () => {
    expect(isDraftEmpty({ customer: null, vehicle: null, form: EMPTY_INTAKE_FORM })).toBe(true);
    expect(isDraftEmpty({ customer: null, vehicle: null, form: { ...EMPTY_INTAKE_FORM, fuelLevel: 0 } })).toBe(false);
    const { intake, expectedHandover } = intakeFromForm({ ...EMPTY_INTAKE_FORM, odometerKm: '41,500', complaint: '  ' });
    expect(intake.odometerKm).toBe(41500);
    expect(intake.complaint).toBeNull();
    expect(expectedHandover).toBeNull();
    expect(parseOdometer('')).toBeNull();
    expect(isOdometerBelowLastVisit('40000', 42000)).toBe(true);
    expect(isOdometerBelowLastVisit('43000', 42000)).toBe(false);
    expect(isOdometerBelowLastVisit('', 42000)).toBe(false);
    expect(isOdometerBelowLastVisit('100', null)).toBe(false);
  });
});

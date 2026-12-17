import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { StaffAlertsDto } from '../../core/api/work.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { SESSION, setup, tick, verifyNoPendingRequests } from '../jobs/jobs.testing';
import { ALERT_POLL_MS, AlertsBellComponent } from './alerts-bell.component';

function alerts(count: number, jobNumber = '1042'): StaffAlertsDto {
  return {
    unreadCount: count,
    alerts: Array.from({ length: count }, (_, i) => ({
      id: `al${jobNumber}-${i}`,
      jobId: 'j1',
      jobNumber,
      registration: 'KL07AB1234',
      kind: 'ApprovalAnswered' as const,
      approvedCount: 1,
      declinedCount: 0,
      customerComment: null,
      estimateVersion: 1,
      createdAt: '2026-12-17T05:00:00Z',
      readAt: null,
    })),
  };
}

const W2 = { ...SESSION, activeWorkshop: { workshopId: 'w2', name: 'Other', role: 'Owner' as const, memberId: 'm9' } };

afterEach(() => verifyNoPendingRequests());

function mount() {
  const { http } = setup();
  const fixture = TestBed.createComponent(AlertsBellComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const count = (): string | null => el.querySelector('[data-testid="alerts-count"]')?.textContent?.trim() ?? null;
  return { http, fixture, count };
}

describe('AlertsBellComponent', () => {
  afterEach(() => vi.useRealTimers());

  it('empties at once and asks the new workshop when the workshop changes', async () => {
    const { http, fixture, count } = mount();
    http.expectOne('/api/alerts').flush(alerts(3));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBe('3');

    TestBed.inject(AuthService).applySession(W2);
    const next = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne('/api/alerts');
    });
    expect(count()).toBeNull();

    next.flush(alerts(1, '2001'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBe('1');
  });

  it("drops a late answer that was meant for the previous workshop", async () => {
    const { http, fixture, count } = mount();
    const old = http.expectOne('/api/alerts');

    TestBed.inject(AuthService).applySession(W2);
    const next = await vi.waitFor(() => {
      fixture.detectChanges();
      const pending = http.match('/api/alerts');
      expect(pending).toHaveLength(1);
      return pending[0];
    });
    // The new workshop answers first; the old one's late answer must not overwrite it.
    next.flush(alerts(1, '2001'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBe('1');
    old.flush(alerts(5));
    await tick();
    fixture.detectChanges();
    expect(count()).toBe('1');
  });

  it('empties and stops asking once signed out', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const { http, fixture, count } = mount();
    http.expectOne('/api/alerts').flush(alerts(2));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBe('2');

    TestBed.inject(AuthService).clearLocalState(false);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBeNull();

    vi.advanceTimersByTime(ALERT_POLL_MS * 3);
    http.expectNone('/api/alerts');
  });
});

async function opened() {
  const mounted = mount();
  const { http, fixture } = mounted;
  http.expectOne('/api/alerts').flush(alerts(2));
  await fixture.whenStable();
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  (el.querySelector('[data-testid="alerts-bell"]') as HTMLButtonElement).click();
  fixture.detectChanges();
  http.expectOne('/api/alerts').flush(alerts(2));
  await fixture.whenStable();
  fixture.detectChanges();
  const panel = (): Element | null => el.querySelector('[data-testid="alerts-panel"]');
  return { ...mounted, el, panel };
}

describe('AlertsBellComponent popover', () => {

  it('opens the list and marks one alert read before opening its job', async () => {
    const { http, fixture, el, panel } = await opened();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    expect(panel()).not.toBeNull();
    expect(el.querySelectorAll('[data-testid="alert-item"]')).toHaveLength(2);

    (el.querySelector('[data-testid="alert-item"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(panel()).toBeNull();
    const read = http.expectOne('/api/alerts/al1042-0/read');
    expect(read.request.method).toBe('POST');
    read.flush(null);
    (await vi.waitFor(() => http.expectOne('/api/alerts'))).flush(alerts(1));
    await vi.waitFor(() => expect(navigate).toHaveBeenCalledWith(['/app/jobs', 'j1']));
  });

  it('marks every alert read', async () => {
    const { http, fixture, el, count } = await opened();
    (el.querySelector('[data-testid="alerts-read-all"]') as HTMLButtonElement).click();
    const all = http.expectOne('/api/alerts/read');
    expect(all.request.method).toBe('POST');
    all.flush(null);
    (await vi.waitFor(() => http.expectOne('/api/alerts'))).flush(alerts(0));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(count()).toBeNull();
  });

  it('closes on Escape and on a tap outside, but not on a tap inside', async () => {
    const { http, fixture, el, panel } = await opened();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    fixture.detectChanges();
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(el.querySelector('[data-testid="alerts-bell"]'));

    (el.querySelector('[data-testid="alerts-bell"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    // Opening the list again asks for fresh alerts.
    http.expectOne('/api/alerts').flush(alerts(2));
    await fixture.whenStable();
    fixture.detectChanges();
    (panel()?.querySelector('p') as HTMLElement).click();
    fixture.detectChanges();
    expect(panel()).not.toBeNull();

    document.body.click();
    fixture.detectChanges();
    expect(panel()).toBeNull();
  });

});

describe('AlertsBellComponent popover after a workshop switch', () => {
  it('does not open the job of an alert from the previous workshop', async () => {
    const { http, fixture, el } = await opened();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    (el.querySelector('[data-testid="alert-item"]') as HTMLButtonElement).click();
    const read = http.expectOne('/api/alerts/al1042-0/read');

    TestBed.inject(AuthService).applySession(W2);
    const fresh = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne('/api/alerts');
    });
    fresh.flush(alerts(0, '2001'));
    read.flush(null);
    // whenStable would resolve before openAlert() resumes after its read; wait a full task so a wrong navigate shows.
    await tick();
    expect(navigate).not.toHaveBeenCalled();
    // The old workshop's read does not ask for alerts again either.
    http.expectNone('/api/alerts');
  });
});

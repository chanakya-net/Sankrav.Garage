import { TestBed } from '@angular/core/testing';
import { IbConfirmService } from '@sankrav.garage/ui';
import type { FavouriteDto } from '../../core/api/work.contracts';
import { AuthService } from '../../core/auth/auth.service';
import { SESSION, setup, tick, verifyNoPendingRequests } from '../jobs/jobs.testing';
import { WorkSettingsComponent, favouriteReasonValid } from './work-settings.component';

const FAVOURITE: FavouriteDto = {
  id: 'f1',
  kind: 'Part',
  description: 'Front brake pads',
  reasonNeeded: null,
  impactIfNotDone: null,
  unit: 'set',
  unitPricePaise: 180_000,
};
const W2 = { ...SESSION, activeWorkshop: { workshopId: 'w2', name: 'Other', role: 'Owner' as const, memberId: 'm9' } };

afterEach(() => verifyNoPendingRequests());

interface Shown {
  linkDays(): number;
  hidePrices(): boolean;
  favourites(): readonly FavouriteDto[];
  saving(): boolean;
  error(): string | null;
}

async function mount(favourites: readonly FavouriteDto[] = []) {
  const { http } = setup();
  const fixture = TestBed.createComponent(WorkSettingsComponent);
  fixture.detectChanges();
  http.expectOne('/api/workshop/work-settings').flush({ approvalLinkDays: 3, hidePricesFromMechanics: true });
  http.expectOne('/api/favourites').flush(favourites);
  const comp = fixture.componentInstance as unknown as Shown;
  await vi.waitFor(() => expect(comp.linkDays()).toBe(3));
  await fixture.whenStable();
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const q = <T extends HTMLElement>(id: string): T => el.querySelector(`[data-testid="${id}"]`) as T;
  const type = (id: string, value: string): void => {
    const input = q<HTMLInputElement>(id);
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  const switchWorkshop = async () => {
    TestBed.inject(AuthService).applySession(W2);
    const settings = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne('/api/workshop/work-settings');
    });
    return { settings, favourites: http.expectOne('/api/favourites') };
  };
  return { http, fixture, comp, el, q, type, switchWorkshop };
}

describe('WorkSettingsComponent loading', () => {
  it('loads again from scratch when the active workshop changes', async () => {
    const { comp, switchWorkshop } = await mount();

    const next = await switchWorkshop();
    // The old workshop's values are gone at once, before the new ones arrive.
    expect(comp.linkDays()).toBe(7);
    expect(comp.hidePrices()).toBe(false);
    next.settings.flush({ approvalLinkDays: 10, hidePricesFromMechanics: false });
    next.favourites.flush([]);

    await vi.waitFor(() => {
      expect(comp.linkDays()).toBe(10);
      expect(comp.hidePrices()).toBe(false);
    });
  });
});

describe('WorkSettingsComponent saving', () => {
  it('saves the link lifetime and price hiding', async () => {
    const { http, comp, q, type } = await mount();
    type('approval-link-days', '5');
    q<HTMLButtonElement>('save-work-settings').click();

    const req = http.expectOne('/api/workshop/work-settings');
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ approvalLinkDays: 5, hidePricesFromMechanics: true });
    req.flush({ approvalLinkDays: 5, hidePricesFromMechanics: true });
    await vi.waitFor(() => expect(comp.saving()).toBe(false));
    expect(comp.linkDays()).toBe(5);
  });

  it('saves a new favourite and shows the list the server returns', async () => {
    const { http, fixture, comp, q, type } = await mount();
    q<HTMLButtonElement>('add-favourite').click();
    fixture.detectChanges();
    type('favourite-description', 'Front brake pads');
    type('favourite-unit', 'set');
    type('favourite-price', '1800');
    q<HTMLButtonElement>('save-favourite').click();

    const req = http.expectOne('/api/favourites');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toMatchObject({ description: 'Front brake pads', unit: 'set', unitPricePaise: 180_000, reasonNeeded: null });
    req.flush(FAVOURITE);
    (await vi.waitFor(() => http.expectOne('/api/favourites'))).flush([FAVOURITE]);
    await vi.waitFor(() => expect(comp.favourites()).toEqual([FAVOURITE]));
    fixture.detectChanges();
    expect(q('favourite-form')).toBeNull();
  });

  it('refuses a favourite reason shorter than 10 characters, as the server does', async () => {
    const { fixture, q, type } = await mount();
    q<HTMLButtonElement>('add-favourite').click();
    fixture.detectChanges();
    type('favourite-description', 'Front brake pads');
    type('favourite-price', '1800');
    type('favourite-reason', 'Worn');
    expect(q<HTMLButtonElement>('save-favourite').disabled).toBe(true);
    expect(q('favourite-reason-error')?.textContent).toContain('work.reasonLength');
    type('favourite-reason', 'Worn to 2 mm');
    expect(q<HTMLButtonElement>('save-favourite').disabled).toBe(false);
    expect(favouriteReasonValid('')).toBe(true);
    expect(favouriteReasonValid('x'.repeat(501))).toBe(false);
  });

  it('removes a favourite after asking', async () => {
    const { http, fixture, comp, q } = await mount([FAVOURITE]);
    vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockResolvedValue(true);
    q<HTMLButtonElement>('remove-favourite').click();

    const req = await vi.waitFor(() => http.expectOne('/api/favourites/f1'));
    expect(req.request.method).toBe('DELETE');
    req.flush(null);
    (await vi.waitFor(() => http.expectOne('/api/favourites'))).flush([]);
    await vi.waitFor(() => expect(comp.favourites()).toEqual([]));
    fixture.detectChanges();
    expect(q('favourite-row')).toBeNull();
  });
});

describe('WorkSettingsComponent answers for the previous workshop', () => {
  it('drops a save answer and its error once the workshop changed', async () => {
    const { http, fixture, comp, q, type, switchWorkshop } = await mount();
    type('approval-link-days', '5');
    q<HTMLButtonElement>('save-work-settings').click();
    const save = http.expectOne((r) => r.method === 'PUT');

    const next = await switchWorkshop();
    save.flush({ code: 'Boom' }, { status: 500, statusText: 'Server Error' });
    // Let the failed save settle completely before looking: its catch and finally must already have run. whenStable is
    // not enough here: test HTTP requests do not hold stability, so it resolves before run()'s catch and finally.
    await tick();
    expect(comp.error()).toBeNull();
    expect(comp.saving()).toBe(true);

    next.settings.flush({ approvalLinkDays: 10, hidePricesFromMechanics: false });
    next.favourites.flush([]);
    await vi.waitFor(() => expect(comp.linkDays()).toBe(10));
    await fixture.whenStable();
    expect(comp.saving()).toBe(false);
    expect(comp.error()).toBeNull();
  });

  it('never shows the old workshop favourites after a late save', async () => {
    const { http, fixture, comp, q, type, switchWorkshop } = await mount();
    q<HTMLButtonElement>('add-favourite').click();
    fixture.detectChanges();
    type('favourite-description', 'Front brake pads');
    type('favourite-price', '1800');
    q<HTMLButtonElement>('save-favourite').click();
    const save = http.expectOne((r) => r.method === 'POST');

    const next = await switchWorkshop();
    next.settings.flush({ approvalLinkDays: 10, hidePricesFromMechanics: false });
    next.favourites.flush([]);
    await vi.waitFor(() => expect(comp.linkDays()).toBe(10));
    save.flush(FAVOURITE);
    await tick();

    http.expectNone('/api/favourites');
    expect(comp.favourites()).toEqual([]);
  });

  it('removes nothing when the workshop changed while the question was open', async () => {
    const { http, comp, q, switchWorkshop } = await mount([FAVOURITE]);
    let answer: (value: boolean) => void = () => undefined;
    vi.spyOn(TestBed.inject(IbConfirmService), 'confirm').mockReturnValue(new Promise((r) => (answer = r)));
    q<HTMLButtonElement>('remove-favourite').click();

    const next = await switchWorkshop();
    next.settings.flush({ approvalLinkDays: 10, hidePricesFromMechanics: false });
    next.favourites.flush([]);
    await vi.waitFor(() => expect(comp.linkDays()).toBe(10));
    answer(true);
    await Promise.resolve();
    await Promise.resolve();
    http.expectNone((r) => r.method === 'DELETE');
  });
});

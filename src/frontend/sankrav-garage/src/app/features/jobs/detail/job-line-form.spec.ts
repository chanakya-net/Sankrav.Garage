import { TestBed } from '@angular/core/testing';
import type { FavouriteDto } from '../../../core/api/work.contracts';
import { JobLineFormComponent } from './job-line-form.component';
import type { LineDraft } from './job-work.store';
import { setup, verifyNoPendingRequests } from '../jobs.testing';

afterEach(() => verifyNoPendingRequests());

const FAVOURITE: FavouriteDto = {
  id: 'f1',
  kind: 'Part',
  description: 'Front brake pads',
  reasonNeeded: 'The pads are worn down to 2 mm',
  impactIfNotDone: 'The car will take longer to stop',
  unit: 'set',
  unitPricePaise: 180_000,
};

function mount(canSetPrices = true) {
  setup();
  const fixture = TestBed.createComponent(JobLineFormComponent);
  fixture.componentRef.setInput('favourites', [FAVOURITE]);
  fixture.componentRef.setInput('canSetPrices', canSetPrices);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const saved: LineDraft[] = [];
  fixture.componentInstance.saved.subscribe((draft) => saved.push(draft));
  const q = <T extends HTMLElement>(id: string): T => el.querySelector(`[data-testid="${id}"]`) as T;
  const type = (id: string, value: string): void => {
    const input = q<HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>(id);
    input.value = value;
    input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
    input.dispatchEvent(new Event('blur'));
    fixture.detectChanges();
  };
  const submit = (): void => {
    q<HTMLFormElement>('line-form').dispatchEvent(new Event('submit'));
    fixture.detectChanges();
  };
  return { fixture, el, saved, q, type, submit };
}

describe('JobLineFormComponent favourites', () => {
  it('keeps the favourite while the line still matches it', () => {
    const { saved, type, submit } = mount();
    type('line-favourite', 'f1');
    submit();
    expect(saved).toHaveLength(1);
    expect(saved[0]).toMatchObject({ favouriteId: 'f1', description: 'Front brake pads', unitPricePaise: 180_000 });
  });

  it('drops the favourite once the description is edited', () => {
    const { saved, type, submit } = mount();
    type('line-favourite', 'f1');
    type('line-description', 'Rear brake pads');
    submit();
    expect(saved[0]).toMatchObject({ favouriteId: null, description: 'Rear brake pads' });
  });

  it('drops the favourite once the price, unit or type is edited', () => {
    for (const [id, value] of [
      ['line-price', '2000'],
      ['line-unit', 'pair'],
      ['line-kind', 'Labour'],
    ] as const) {
      TestBed.resetTestingModule();
      const { saved, type, submit } = mount();
      type('line-favourite', 'f1');
      type(id, value);
      submit();
      expect(saved[0]?.favouriteId, id).toBeNull();
    }
  });

  it('shows no favourite in the picker once an edit unlinks it', () => {
    const { q, type } = mount();
    type('line-favourite', 'f1');
    expect(q<HTMLSelectElement>('line-favourite').value).toBe('f1');
    type('line-description', 'Rear brake pads');
    expect(q<HTMLSelectElement>('line-favourite').value).toBe('');
  });

  it('keeps the favourite when only the quantity changes', () => {
    const { saved, type, submit } = mount();
    type('line-favourite', 'f1');
    type('line-quantity', '2');
    submit();
    expect(saved[0]).toMatchObject({ favouriteId: 'f1', quantity: '2' });
  });
});

describe('JobLineFormComponent why-needed and impact', () => {
  it('refuses a reason shorter than 10 characters and says why', () => {
    const { saved, type, submit, q } = mount();
    type('line-description', 'Brake pads');
    type('line-reason', 'Worn');
    submit();
    expect(saved).toHaveLength(0);
    expect(q('line-reason-error')?.textContent).toContain('work.reasonLength');
    expect(q('line-reason').getAttribute('aria-invalid')).toBe('true');
  });

  it('refuses an impact shorter than 10 characters', () => {
    const { saved, type, submit, q } = mount();
    type('line-description', 'Brake pads');
    type('line-impact', 'Unsafe');
    submit();
    expect(saved).toHaveLength(0);
    expect(q('line-impact-error')).not.toBeNull();
  });

  it('accepts empty reasons while drafting, and 10 to 500 characters', () => {
    const { saved, type, submit } = mount();
    type('line-description', 'Brake pads');
    submit();
    expect(saved).toHaveLength(1);
    expect(saved[0]).toMatchObject({ reasonNeeded: null, impactIfNotDone: null });

    type('line-reason', 'Worn to 2mm');
    type('line-impact', 'x'.repeat(500));
    submit();
    expect(saved).toHaveLength(2);
    expect(saved[1]?.reasonNeeded).toBe('Worn to 2mm');
  });

  it('shows the plain-language hint', () => {
    const { q } = mount();
    expect(q('line-reason-hint')?.textContent).toContain('work.reasonHint');
  });
});

describe('JobLineFormComponent required text', () => {
  it('refuses a description of spaces only and says why', () => {
    const { saved, type, submit, q } = mount();
    type('line-description', '   ');
    submit();
    expect(saved).toHaveLength(0);
    expect(q('line-description-error')?.textContent).toContain('work.descriptionRequired');
    expect(q('line-description').getAttribute('aria-invalid')).toBe('true');
    expect(q('line-description').getAttribute('aria-describedby')).toBe('line-description-error');
  });

  it('refuses a unit of spaces only and says why', () => {
    const { saved, type, submit, q } = mount();
    type('line-description', 'Brake pads');
    type('line-unit', '  ');
    submit();
    expect(saved).toHaveLength(0);
    expect(q('line-unit-error')?.textContent).toContain('work.unitRequired');
    expect(q('line-unit').getAttribute('aria-invalid')).toBe('true');
  });

  it('shows no required error before the person has touched the box or saved', () => {
    const { q } = mount();
    expect(q('line-description-error')).toBeNull();
    expect(q('line-description').getAttribute('aria-invalid')).toBe('false');
  });

  it('saves the trimmed text once there is something to save', () => {
    const { saved, type, submit, q } = mount();
    type('line-description', '  Brake pads  ');
    type('line-unit', ' set ');
    submit();
    expect(saved[0]).toMatchObject({ description: 'Brake pads', unit: 'set' });
    expect(q('line-description-error')).toBeNull();
    expect(q('line-unit-error')).toBeNull();
  });
});

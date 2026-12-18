import type { CustomerDto, VehicleDto } from '../api/jobs.contracts';

/** Typed values of the intake form; blanks stay as empty strings until the job is opened. */
export interface IntakeFormValue {
  readonly odometerKm: string;
  readonly fuelLevel: number | null;
  readonly complaint: string;
  readonly requestedWork: string;
  readonly belongings: string;
  readonly existingDamage: string;
  readonly expectedHandover: string;
}

export interface IntakeDraft {
  readonly customer: CustomerDto | null;
  readonly vehicle: VehicleDto | null;
  readonly form: IntakeFormValue;
  /** Made once per draft on the first submit and reused on every retry so a lost reply never opens two jobs. */
  readonly requestKey: string | null;
  readonly savedAt: string;
  readonly estimate?: string;
  readonly step?: 'details' | 'photos' | 'estimate';
  readonly pending?: boolean;
}

export const EMPTY_INTAKE_FORM: IntakeFormValue = {
  odometerKm: '',
  fuelLevel: null,
  complaint: '',
  requestedWork: '',
  belongings: '',
  existingDamage: '',
  expectedHandover: '',
};

const DRAFT_KEY_PREFIX = 'garage.intake-draft.v1.';

/** Drafts live on this phone only, scoped to one person in one workshop. */
export function intakeDraftKey(userId: string, workshopId: string): string {
  return `${DRAFT_KEY_PREFIX}${userId}.${workshopId}`;
}

function restoredStep(step: IntakeDraft['step']): IntakeDraft['step'] {
  return step === 'estimate' || step === 'photos' ? step : 'details';
}

export function loadIntakeDraft(userId: string, workshopId: string): IntakeDraft | null {
  const key = intakeDraftKey(userId, workshopId);
  try {
    const raw = globalThis.localStorage?.getItem(key);
    if (!raw) {
      return null;
    }
    const parsed = JSON.parse(raw) as Partial<IntakeDraft>;
    if (!parsed || typeof parsed !== 'object' || !parsed.form) {
      globalThis.localStorage?.removeItem(key);
      return null;
    }
    return {
      customer: parsed.customer ?? null,
      vehicle: parsed.vehicle ?? null,
      form: { ...EMPTY_INTAKE_FORM, ...parsed.form },
      requestKey: typeof parsed.requestKey === 'string' ? parsed.requestKey : null,
      estimate: typeof parsed.estimate === 'string' ? parsed.estimate : '',
      step: restoredStep(parsed.step),
      pending: parsed.pending === true,
      savedAt: parsed.savedAt ?? new Date().toISOString(),
    };
  } catch {
    try {
      globalThis.localStorage?.removeItem(key);
    } catch {
      // Ignore storage access errors.
    }
    return null;
  }
}

export function saveIntakeDraft(userId: string, workshopId: string, draft: IntakeDraft): void {
  try {
    globalThis.localStorage?.setItem(intakeDraftKey(userId, workshopId), JSON.stringify(draft));
  } catch {
    // Ignore quota or restricted storage failures; the draft is a convenience only.
  }
}

export function removeIntakeDraft(userId: string, workshopId: string): void {
  try {
    globalThis.localStorage?.removeItem(intakeDraftKey(userId, workshopId));
  } catch {
    // Ignore storage access errors.
  }
}

/** Shared-phone rule: sign-out removes every intake draft on this phone, for every person and workshop. */
export function clearAllIntakeDrafts(): void {
  try {
    const storage = globalThis.localStorage;
    if (!storage) {
      return;
    }
    const keys: string[] = [];
    for (let i = 0; i < storage.length; i++) {
      const key = storage.key(i);
      if (key?.startsWith(DRAFT_KEY_PREFIX)) {
        keys.push(key);
      }
    }
    keys.forEach((key) => storage.removeItem(key));
  } catch {
    // Ignore storage access errors in restricted browsers.
  }
}

export function isDraftEmpty(draft: Pick<IntakeDraft, 'customer' | 'vehicle' | 'form'>): boolean {
  const form = draft.form;
  return (
    !draft.customer &&
    !draft.vehicle &&
    form.fuelLevel === null &&
    [form.odometerKm, form.complaint, form.requestedWork, form.belongings, form.existingDamage, form.expectedHandover]
      .every((value) => !value.trim())
  );
}

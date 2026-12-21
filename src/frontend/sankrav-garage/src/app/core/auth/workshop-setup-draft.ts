import { isSharedPhone } from './shared-phone';

const KEY = 'garage.workshop-setup-draft';
const MAX_AGE = 30 * 60_000;

interface WorkshopDetails {
  name: string;
  phone: string;
  address: string;
}

/** A two-step detour leaves the site. Only this tab, for the same person and phone mode, may resume. */
export function saveSetup(userId: string, details: WorkshopDetails): void {
  sessionStorage.setItem(KEY, JSON.stringify({ userId, details, shared: isSharedPhone(), expires: Date.now() + MAX_AGE }));
}

export function readSetup(userId: string): WorkshopDetails | null {
  try {
    const value = sessionStorage.getItem(KEY);
    if (!value) return null;
    const draft = JSON.parse(value);
    if (draft.userId === userId && draft.shared === isSharedPhone() && draft.expires > Date.now()) return draft.details;
    sessionStorage.removeItem(KEY);
  } catch {
    return null;
  }
  return null;
}

export function discardSetup(): void {
  sessionStorage.removeItem(KEY);
}

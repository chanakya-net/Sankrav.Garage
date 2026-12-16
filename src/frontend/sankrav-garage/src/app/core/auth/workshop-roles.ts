import type { WorkshopRole } from '../api/garage.contracts';

const DESK_ROLES: readonly WorkshopRole[] = ['Owner', 'Manager', 'Adviser'];

/** Owner, Manager and Adviser open jobs, edit intake, manage customers and assign work. */
export function isDeskRole(role: WorkshopRole | null | undefined): boolean {
  return !!role && DESK_ROLES.includes(role);
}

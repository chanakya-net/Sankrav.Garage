import { formatZonedInstant, type IbTagTone } from '@sankrav.garage/ui';
import type { JobDelayReason, JobDetailDto, JobIntakeDto, JobWorkStatus } from '../api/jobs.contracts';
import type { IntakeFormValue } from './intake-draft.storage';

/** Kept in core/auth so the route guards do not pull the job presentation helpers into the first load. */
export { isDeskRole } from '../auth/workshop-roles';

export function statusTone(status: JobWorkStatus): IbTagTone {
  switch (status) {
    case 'Open':
      return 'info';
    case 'InProgress':
      return 'primary';
    case 'WorkComplete':
    case 'Delivered':
      return 'success';
    case 'Cancelled':
      return 'danger';
    default:
      return 'neutral';
  }
}

export function isClosedStatus(status: JobWorkStatus): boolean {
  return status === 'Delivered' || status === 'Cancelled';
}

export function hasDelay(reason: JobDelayReason | null | undefined): reason is Exclude<JobDelayReason, 'None'> {
  return !!reason && reason !== 'None';
}

/** An instant shown in the workshop's own zone (never the phone's), in the active language. */
export function formatWorkshopTime(value: string | null | undefined, locale: string, timeZone: string): string {
  const zone = timeZone || 'UTC';
  try {
    return formatZonedInstant(value, { locale, timeZone: zone, zoneLabel: zoneAbbreviation(zone, locale) }) ?? '';
  } catch {
    return value ?? '';
  }
}

/** A short stamp for lists: day, month and time in the workshop's zone, without the year or zone name. */
export function formatWorkshopShort(value: string | null | undefined, locale: string, timeZone: string): string {
  if (!value) {
    return '';
  }
  try {
    return new Intl.DateTimeFormat(locale, {
      timeZone: timeZone || 'UTC',
      day: 'numeric',
      month: 'short',
      hour: '2-digit',
      minute: '2-digit',
    }).format(new Date(value));
  } catch {
    return value;
  }
}

/** Today's calendar date (yyyy-MM-dd) in the workshop's zone. */
export function workshopToday(timeZone: string, now: Date = new Date()): string {
  try {
    return new Intl.DateTimeFormat('en-CA', { timeZone: timeZone || 'UTC' }).format(now);
  } catch {
    return now.toISOString().slice(0, 10);
  }
}

/** The handover date has passed and the car is still being worked on. */
export function isHandoverOverdue(
  expectedHandover: string | null | undefined,
  status: JobWorkStatus,
  timeZone: string,
  now: Date = new Date(),
): boolean {
  if (!expectedHandover || isClosedStatus(status) || status === 'WorkComplete') {
    return false;
  }
  return expectedHandover < workshopToday(timeZone, now);
}

/** A calendar date (yyyy-MM-dd) has no zone; format it at UTC so it never shifts a day. */
export function formatCalendarDate(value: string | null | undefined, locale: string): string {
  if (!value) {
    return '';
  }
  const parsed = new Date(`${value}T00:00:00Z`);
  if (Number.isNaN(parsed.getTime())) {
    return value;
  }
  try {
    return new Intl.DateTimeFormat(locale, { timeZone: 'UTC', day: 'numeric', month: 'short', year: 'numeric' }).format(
      parsed,
    );
  } catch {
    return value;
  }
}

function zoneAbbreviation(timeZone: string, locale: string): string {
  try {
    const parts = new Intl.DateTimeFormat(locale, { timeZone, timeZoneName: 'short' }).formatToParts(new Date());
    return parts.find((part) => part.type === 'timeZoneName')?.value ?? timeZone;
  } catch {
    return timeZone;
  }
}

function blankToNull(value: string): string | null {
  const trimmed = value.trim();
  return trimmed ? trimmed : null;
}

export function parseOdometer(value: string): number | null {
  const digits = value.replace(/\D/g, '');
  if (!digits) {
    return null;
  }
  const parsed = Number.parseInt(digits, 10);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

export function intakeFromForm(form: IntakeFormValue): { intake: JobIntakeDto; expectedHandover: string | null } {
  return {
    intake: {
      odometerKm: parseOdometer(form.odometerKm),
      fuelLevel: form.fuelLevel,
      complaint: blankToNull(form.complaint),
      requestedWork: blankToNull(form.requestedWork),
      belongings: blankToNull(form.belongings),
      existingDamage: blankToNull(form.existingDamage),
    },
    expectedHandover: blankToNull(form.expectedHandover),
  };
}

export function formFromJob(job: Pick<JobDetailDto, 'intake' | 'expectedHandover'>): IntakeFormValue {
  const intake = job.intake;
  return {
    odometerKm: intake.odometerKm === null ? '' : String(intake.odometerKm),
    fuelLevel: intake.fuelLevel,
    complaint: intake.complaint ?? '',
    requestedWork: intake.requestedWork ?? '',
    belongings: intake.belongings ?? '',
    existingDamage: intake.existingDamage ?? '',
    expectedHandover: job.expectedHandover ?? '',
  };
}

/** A lower reading than the last visit is a warning only: instrument clusters get replaced. */
export function isOdometerBelowLastVisit(odometer: string, lastOdometerKm: number | null | undefined): boolean {
  const reading = parseOdometer(odometer);
  return reading !== null && lastOdometerKm !== null && lastOdometerKm !== undefined && reading < lastOdometerKm;
}

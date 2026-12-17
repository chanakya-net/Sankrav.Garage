import type { TranslocoService } from '@jsverse/transloco';
import type { JobDetailDto } from '../../../core/api/jobs.contracts';
import { formatCalendarDate } from '../../../core/jobs/job-presentation';

/** Fields compared in the conflict dialog, in screen order. */
export const COMPARED_FIELDS = [
  'workStatus',
  'delayReason',
  'assignee',
  'expectedHandover',
  'odometerKm',
  'fuelLevel',
  'complaint',
  'requestedWork',
  'belongings',
  'existingDamage',
] as const;

export type ComparedField = (typeof COMPARED_FIELDS)[number];

const FIELD_ALIASES: Readonly<Record<string, string>> = {
  status: 'workStatus',
  workstatus: 'workStatus',
  delay: 'delayReason',
  delayreason: 'delayReason',
  assigneememberid: 'assignee',
  assigneename: 'assignee',
  assignedto: 'assignee',
  odometer: 'odometerKm',
  odometerkm: 'odometerKm',
  fuel: 'fuelLevel',
  fuellevel: 'fuelLevel',
  requestedwork: 'requestedWork',
  existingdamage: 'existingDamage',
  expectedhandover: 'expectedHandover',
  handover: 'expectedHandover',
  customername: 'customerName',
  registrationnumber: 'registrationNumber',
  notebody: 'note',
  body: 'note',
};

/** Server field names may arrive as camelCase, PascalCase or dotted paths (intake.complaint). */
export function normalizeField(field: string): string {
  const last = field.split('.').pop() ?? field;
  const lower = last.toLowerCase();
  return FIELD_ALIASES[lower] ?? (last.charAt(0).toLowerCase() + last.slice(1));
}

/** Pulls one compared field out of a job as raw text (null when not recorded). */
export function rawJobField(job: JobDetailDto, field: ComparedField): string | null {
  switch (field) {
    case 'workStatus':
      return job.workStatus;
    case 'delayReason':
      return job.delayReason;
    case 'assignee':
      return job.assignee?.displayName ?? null;
    case 'expectedHandover':
      return job.expectedHandover;
    default: {
      const value = job.intake[field];
      return value === null || value === undefined ? null : String(value);
    }
  }
}

export class JobFieldFormatter {
  constructor(
    private readonly transloco: TranslocoService,
    private readonly locale: string,
  ) {}

  label(field: string): string {
    const normalized = normalizeField(field);
    const key = `jobs.fields.${normalized}`;
    const translated = this.transloco.translate(key);
    return translated && translated !== key ? translated : field;
  }

  /** Human text for a raw value; empty and null both read as "not recorded". */
  value(field: string, raw: string | null): string {
    if (raw === null || raw.trim() === '') {
      return this.transloco.translate('jobs.detail.notRecorded');
    }
    switch (normalizeField(field)) {
      case 'workStatus':
        return this.translateOr(`jobs.status.${raw}`, raw);
      case 'delayReason':
        return this.translateOr(`jobs.delay.${raw}`, raw);
      case 'fuelLevel':
        return this.transloco.translate('intake.fuelStep', { step: raw });
      case 'odometerKm':
        return this.transloco.translate('jobs.detail.odometerValue', { km: this.groupDigits(raw) });
      case 'registrationNumber':
        return raw.toLocaleUpperCase('en-IN');
      case 'expectedHandover':
        return formatCalendarDate(raw, this.locale);
      case 'endsAt':
        return formatCalendarDate(raw.slice(0, 10), this.locale);
      case 'method':
        return this.translateOr(`documents.shareMethod.${raw}`, raw);
      case 'reason':
        return this.translateOr(`documents.lockReason.${raw}`, raw);
      default:
        return raw;
    }
  }

  /** 74444 reads as 74,444 (Indian grouping in en-IN). */
  private groupDigits(raw: string): string {
    const value = Number(raw);
    if (!Number.isFinite(value)) {
      return raw;
    }
    try {
      return new Intl.NumberFormat(this.locale).format(value);
    } catch {
      return raw;
    }
  }

  private translateOr(key: string, fallback: string): string {
    const translated = this.transloco.translate(key);
    return translated && translated !== key ? translated : fallback;
  }
}

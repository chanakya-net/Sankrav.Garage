import fs from 'node:fs';
import path from 'node:path';
import { TestBed } from '@angular/core/testing';
import { TranslocoService, TranslocoTestingModule } from '@jsverse/transloco';
import { JOB_EVENT_KINDS } from '../../../core/api/jobs.contracts';
import { SUPPORTED_LANGUAGES } from '../../../core/i18n/language.constants';
import { HISTORY_FIELDS, JobFieldFormatter } from './job-field-format';

type Pack = { jobs: { history: Record<string, string>; fields: Record<string, string> } };

const read = (lang: string): Pack =>
  JSON.parse(fs.readFileSync(path.resolve(process.cwd(), `public/assets/i18n/${lang}.json`), 'utf8')) as Pack;

describe('job history kinds and fields', () => {
  it('lists every JobEventKind the server sends, Stage 5 included', () => {
    expect(JOB_EVENT_KINDS).toHaveLength(36);
    expect(JOB_EVENT_KINDS.slice(17)).toEqual([
      'LineAdded',
      'LineChanged',
      'LineRemoved',
      'EstimateCreated',
      'ApprovalRequestSent',
      'ApprovalRequestResent',
      'ApprovalRequestCancelled',
      'ApprovalRequestReplaced',
      'ApprovalRequestOpened',
      'ApprovalRequestLocked',
      'ApprovalRequestExpired',
      'ApprovalEmailFailed',
      'ApprovalRecorded',
      'WorkRecorded',
      'WorkCorrected',
      'JobCompleted',
      'JobDelivered',
      'CustomerChanged',
      'CustomerMessageRequested',
    ]);
  });

  it('has a history title for every kind and a label for every field in all 9 languages', () => {
    for (const lang of SUPPORTED_LANGUAGES) {
      const pack = read(lang);
      for (const kind of JOB_EVENT_KINDS) {
        expect(pack.jobs.history[kind], `${lang} jobs.history.${kind}`).toBeTruthy();
      }
      for (const field of HISTORY_FIELDS) {
        expect(pack.jobs.fields[field], `${lang} jobs.fields.${field}`).toBeTruthy();
      }
    }
  });

  it('labels and formats Stage 5 fields in plain words', () => {
    TestBed.configureTestingModule({
      imports: [
        TranslocoTestingModule.forRoot({
          langs: { 'en-IN': read('en-IN') },
          translocoConfig: { availableLangs: ['en-IN'], defaultLang: 'en-IN' },
          preloadLangs: true,
        }),
      ],
    });
    const format = new JobFieldFormatter(TestBed.inject(TranslocoService), 'en-IN');

    expect(format.label('unitPricePaise')).toBe('Price per unit');
    expect(format.label('reasonNeeded')).toBe('Why it is needed');
    expect(format.label('externalBillNumber')).toBe('Bill number');
    expect(format.value('unitPricePaise', '180000')).toBe('₹1,800');
    expect(format.value('kind', 'Labour')).toBe('Labour');
    expect(format.value('approval', 'PartlyApproved')).toBe('Partly approved');
    expect(format.value('method', 'Phone')).toBe('Phone call');
    expect(format.value('method', 'copy')).toBe('Copied link');
    expect(format.value('priceChanged', 'true')).toBe('Changed (amount hidden)');
    expect(format.label('message')).toBe('Message');
    expect(format.value('message', 'JobReceived')).toBe('Vehicle received');
    expect(format.label('messages')).toBe('WhatsApp messages');
    expect(format.value('messages', 'yes')).toBe('Allowed');
    expect(format.value('messages', 'no')).toBe('Not allowed');
    expect(format.value('messages', null)).toBe('Not recorded');
    expect(format.value('line', 'Front brake pads')).toBe('Front brake pads');
  });
});

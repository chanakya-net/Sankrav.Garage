import { describe, expect, it } from 'vitest';
import { isCustomerPage, isDocumentRoute, isPhotoUpload } from './proxy-routes';

describe('proxy routes', () => {
  it('gives the Stage 5 routes that render a PDF the 30 s document timeout', () => {
    expect(isDocumentRoute('/api/jobs/7f1c/estimates')).toBe(true);
    expect(isDocumentRoute('/api/jobs/7f1c/completion')).toBe(true);
    expect(isDocumentRoute('/api/jobs/7f1c/delivery')).toBe(true);
  });

  it('keeps the earlier document routes and customer pages on the document timeout', () => {
    expect(isDocumentRoute('/api/jobs/7f1c/documents')).toBe(true);
    expect(isDocumentRoute('/api/documents/9a/pdf')).toBe(true);
    expect(isDocumentRoute('/d/token')).toBe(true);
    expect(isDocumentRoute('/a/token')).toBe(true);
    expect(isCustomerPage('/a')).toBe(true);
  });

  it('leaves ordinary API calls on the short timeout', () => {
    expect(isDocumentRoute('/api/jobs/7f1c/work')).toBe(false);
    expect(isDocumentRoute('/api/jobs/7f1c/lines')).toBe(false);
    expect(isDocumentRoute('/api/estimates/9a/approval-requests')).toBe(false);
    expect(isDocumentRoute('/api/jobs/7f1c/estimates/extra')).toBe(false);
    expect(isDocumentRoute('/apiary/estimates')).toBe(false);
    expect(isCustomerPage('/app/jobs')).toBe(false);
  });

  it('only treats a PUT of one photo as an upload', () => {
    expect(isPhotoUpload('/api/jobs/1/photos/2', 'PUT')).toBe(true);
    expect(isPhotoUpload('/api/jobs/1/photos/2', 'GET')).toBe(false);
    expect(isPhotoUpload('/api/jobs/1/photos', 'PUT')).toBe(false);
  });
});

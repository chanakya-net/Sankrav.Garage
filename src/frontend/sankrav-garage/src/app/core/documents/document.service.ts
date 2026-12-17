import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type {
  CreateDocumentLinkRequest,
  CreateDocumentRequest,
  CreatedDocumentLinkDto,
  DocumentPreviewDto,
  DocumentShareChannel,
  DocumentVersionDto,
  JobDocumentsDto,
  PreviewDocumentRequest,
  ResendAccessCodeResultDto,
  WorkshopDocumentSettingsDto,
} from '../api/documents.contracts';

/** API calls for frozen customer documents, share links, PDF downloads and workshop document settings. */
@Injectable({ providedIn: 'root' })
export class DocumentService {
  private readonly http = inject(HttpClient);

  listForJob(jobId: string): Observable<JobDocumentsDto> {
    return this.http.get<JobDocumentsDto>(`/api/jobs/${encodeURIComponent(jobId)}/documents`);
  }

  preview(jobId: string, body: PreviewDocumentRequest): Observable<DocumentPreviewDto> {
    return this.http.post<DocumentPreviewDto>(`/api/jobs/${encodeURIComponent(jobId)}/documents/preview`, body);
  }

  createVersion(jobId: string, body: CreateDocumentRequest): Observable<DocumentVersionDto> {
    return this.http.post<DocumentVersionDto>(`/api/jobs/${encodeURIComponent(jobId)}/documents`, body);
  }

  downloadPdf(documentId: string): Observable<Blob> {
    return this.http.get(`/api/documents/${encodeURIComponent(documentId)}/pdf`, { responseType: 'blob' });
  }

  createLink(documentId: string, body: CreateDocumentLinkRequest): Observable<CreatedDocumentLinkDto> {
    return this.http.post<CreatedDocumentLinkDto>(`/api/documents/${encodeURIComponent(documentId)}/links`, body);
  }

  recordLinkShared(linkId: string, channel: DocumentShareChannel = 'share'): Observable<void> {
    return this.http.post<void>(`/api/document-links/${encodeURIComponent(linkId)}/shared`, { channel });
  }

  resendCode(linkId: string): Observable<ResendAccessCodeResultDto> {
    return this.http.post<ResendAccessCodeResultDto>(`/api/document-links/${encodeURIComponent(linkId)}/resend-code`, {});
  }

  revokeLink(linkId: string): Observable<void> {
    return this.http.delete<void>(`/api/document-links/${encodeURIComponent(linkId)}`);
  }

  getSettings(): Observable<WorkshopDocumentSettingsDto> {
    return this.http.get<WorkshopDocumentSettingsDto>('/api/workshop/document-settings');
  }

  updateSettings(body: WorkshopDocumentSettingsDto): Observable<WorkshopDocumentSettingsDto> {
    return this.http.put<WorkshopDocumentSettingsDto>('/api/workshop/document-settings', body);
  }
}

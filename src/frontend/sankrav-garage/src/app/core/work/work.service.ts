import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type {
  FavouriteDto,
  FavouriteRequest,
  JobLineRequest,
  JobWorkDto,
  RecordApprovalRequest,
  StaffAlertsDto,
  WorkDocumentResult,
  WorkEntryRequest,
  WorkSettingsDto,
} from '../api/work.contracts';

const id = encodeURIComponent;

export interface CompleteJobBody {
  readonly expectedRevision: number;
  readonly requestKey: string;
  readonly language: string;
  readonly differenceReason: string | null;
  readonly externalBillNumber: string | null;
}

/**
 * API calls for the Work tab: lines, what was used, estimates, approvals, completion and delivery.
 * The approval link is emailed to the customer by the server and never comes back here.
 */
@Injectable({ providedIn: 'root' })
export class WorkService {
  private readonly http = inject(HttpClient);

  get(jobId: string): Observable<JobWorkDto> {
    return this.http.get<JobWorkDto>(`/api/jobs/${id(jobId)}/work`);
  }

  addLine(jobId: string, body: JobLineRequest): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/jobs/${id(jobId)}/lines`, body);
  }

  updateLine(jobId: string, lineId: string, body: JobLineRequest): Observable<JobWorkDto> {
    return this.http.patch<JobWorkDto>(`/api/jobs/${id(jobId)}/lines/${id(lineId)}`, body);
  }

  removeLine(jobId: string, lineId: string, expectedRevision: number): Observable<JobWorkDto> {
    return this.http.delete<JobWorkDto>(`/api/jobs/${id(jobId)}/lines/${id(lineId)}`, { body: { expectedRevision } });
  }

  recordEntry(jobId: string, lineId: string, body: WorkEntryRequest): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/jobs/${id(jobId)}/lines/${id(lineId)}/entries`, body);
  }

  createEstimate(jobId: string, expectedRevision: number, requestKey: string, language: string): Observable<WorkDocumentResult> {
    return this.http.post<WorkDocumentResult>(`/api/jobs/${id(jobId)}/estimates`, { expectedRevision, requestKey, language });
  }

  sendForApproval(documentId: string): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/estimates/${id(documentId)}/approval-requests`, {});
  }

  resendRequest(requestId: string): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/approval-requests/${id(requestId)}/resend`, {});
  }

  cancelRequest(requestId: string): Observable<JobWorkDto> {
    return this.http.delete<JobWorkDto>(`/api/approval-requests/${id(requestId)}`);
  }

  recordApproval(documentId: string, body: RecordApprovalRequest): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/estimates/${id(documentId)}/approval`, body);
  }

  complete(jobId: string, body: CompleteJobBody): Observable<WorkDocumentResult> {
    return this.http.post<WorkDocumentResult>(`/api/jobs/${id(jobId)}/completion`, body);
  }

  deliver(jobId: string, expectedRevision: number, externalBillNumber: string | null): Observable<JobWorkDto> {
    return this.http.post<JobWorkDto>(`/api/jobs/${id(jobId)}/delivery`, { expectedRevision, externalBillNumber });
  }

  listFavourites(): Observable<readonly FavouriteDto[]> {
    return this.http.get<readonly FavouriteDto[]>('/api/favourites');
  }

  saveFavourite(body: FavouriteRequest, favouriteId?: string): Observable<FavouriteDto> {
    return favouriteId
      ? this.http.put<FavouriteDto>(`/api/favourites/${id(favouriteId)}`, body)
      : this.http.post<FavouriteDto>('/api/favourites', body);
  }

  removeFavourite(favouriteId: string): Observable<void> {
    return this.http.delete<void>(`/api/favourites/${id(favouriteId)}`);
  }

  getSettings(): Observable<WorkSettingsDto> {
    return this.http.get<WorkSettingsDto>('/api/workshop/work-settings');
  }

  updateSettings(body: WorkSettingsDto): Observable<WorkSettingsDto> {
    return this.http.put<WorkSettingsDto>('/api/workshop/work-settings', body);
  }

  listAlerts(): Observable<StaffAlertsDto> {
    return this.http.get<StaffAlertsDto>('/api/alerts');
  }

  markAlertRead(alertId: string): Observable<void> {
    return this.http.post<void>(`/api/alerts/${id(alertId)}/read`, {});
  }

  markAllAlertsRead(): Observable<void> {
    return this.http.post<void>('/api/alerts/read', {});
  }
}

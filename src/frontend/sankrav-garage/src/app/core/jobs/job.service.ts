import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type {
  AddNoteRequest,
  ChangeAssignmentRequest,
  ChangeStatusRequest,
  JobAssigneeDto,
  JobBookDto,
  JobBookQuery,
  JobDetailDto,
  JobEventDto,
  JobNoteDto,
  JobRevisionConflictProblem,
  OpenJobRequest,
  UpdateIntakeRequest,
} from '../api/jobs.contracts';
import type { JobMessagesDto, SendJobMessageRequest } from '../api/messages.contracts';

export const REVISION_CONFLICT_CODE = 'Job.RevisionConflict';

/** Data access for jobs. Methods return cold observables; stores subscribe and can cancel them. */
@Injectable({ providedIn: 'root' })
export class JobService {
  private readonly http = inject(HttpClient);

  list(query: JobBookQuery = {}): Observable<JobBookDto> {
    let params = new HttpParams();
    if (query.statuses && query.statuses.length > 0) {
      params = params.set('status', query.statuses.join(','));
    }
    if (query.assigned) {
      params = params.set('assigned', query.assigned);
    }
    const search = query.search?.trim();
    if (search) {
      params = params.set('search', search);
    }
    return this.http.get<JobBookDto>('/api/jobs', { params });
  }

  listAssignees(): Observable<readonly JobAssigneeDto[]> {
    return this.http.get<readonly JobAssigneeDto[]>('/api/jobs/assignees');
  }

  /** 201 for a new job, 200 when the same request key is replayed: both return the one job. */
  open(request: OpenJobRequest): Observable<JobDetailDto> {
    return this.http.post<JobDetailDto>('/api/jobs', request);
  }

  get(jobId: string): Observable<JobDetailDto> {
    return this.http.get<JobDetailDto>(`/api/jobs/${jobId}`);
  }

  updateIntake(jobId: string, request: UpdateIntakeRequest): Observable<JobDetailDto> {
    return this.http.patch<JobDetailDto>(`/api/jobs/${jobId}/intake`, request);
  }

  changeStatus(jobId: string, request: ChangeStatusRequest): Observable<JobDetailDto> {
    return this.http.post<JobDetailDto>(`/api/jobs/${jobId}/status`, request);
  }

  changeAssignment(jobId: string, request: ChangeAssignmentRequest): Observable<JobDetailDto> {
    return this.http.put<JobDetailDto>(`/api/jobs/${jobId}/assignment`, request);
  }

  addNote(jobId: string, request: AddNoteRequest): Observable<JobNoteDto> {
    return this.http.post<JobNoteDto>(`/api/jobs/${jobId}/notes`, request);
  }

  messages(jobId: string): Observable<JobMessagesDto> {
    return this.http.get<JobMessagesDto>(`/api/jobs/${jobId}/messages`);
  }

  /** Asks for a WhatsApp message to the customer. The server chooses the number and the text. */
  sendMessage(jobId: string, request: SendJobMessageRequest): Observable<JobMessagesDto> {
    return this.http.post<JobMessagesDto>(`/api/jobs/${jobId}/messages`, request);
  }

  /** Stops a message that is still held back, before it reaches the customer. */
  stopMessage(jobId: string, messageId: string): Observable<JobMessagesDto> {
    return this.http.post<JobMessagesDto>(`/api/jobs/${jobId}/messages/${messageId}/stop`, null);
  }

  history(jobId: string): Observable<readonly JobEventDto[]> {
    return this.http.get<readonly JobEventDto[]>(`/api/jobs/${jobId}/history`);
  }
}

/** The server's current job when a change was refused because the job moved on, otherwise null. */
export function extractRevisionConflict(err: unknown): JobDetailDto | null {
  if (!(err instanceof HttpErrorResponse) || err.status !== 409) {
    return null;
  }
  const problem = err.error as JobRevisionConflictProblem | null;
  return problem?.code === REVISION_CONFLICT_CODE && problem.current ? problem.current : null;
}

/** True when the reply never arrived (network drop, timeout) or the server failed before answering. */
export function isRetryableFailure(err: unknown): boolean {
  return err instanceof HttpErrorResponse && (err.status === 0 || err.status >= 500);
}

/** A v4 UUID made on this phone for request keys and note ids. */
export function newClientId(): string {
  const cryptoApi = globalThis.crypto;
  if (typeof cryptoApi?.randomUUID === 'function') {
    return cryptoApi.randomUUID();
  }
  const bytes = new Uint8Array(16);
  cryptoApi.getRandomValues(bytes);
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

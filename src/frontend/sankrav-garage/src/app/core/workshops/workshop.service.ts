import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { type Observable, map, tap } from 'rxjs';
import type {
  CreateWorkshopResponse,
  StaffInvitationDto,
  WorkshopDto,
  WorkshopMemberDto,
  WorkshopRole,
} from '../api/garage.contracts';
import { isSameDevice } from '../auth/session-record';
import { AuthService } from '../auth/auth.service';

export interface CreateWorkshopPayload {
  readonly requestKey?: string;
  readonly name: string;
  readonly phone: string;
  readonly address: string;
  readonly timeZone?: string;
  readonly documentLanguage?: string;
}

@Injectable({ providedIn: 'root' })
export class WorkshopService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  /** The reply carries a session for the new workshop; it is installed before the caller sees the reply. */
  createWorkshop(payload: CreateWorkshopPayload): Observable<CreateWorkshopResponse> {
    const initial = this.auth.session();
    return this.http
      .post<CreateWorkshopResponse>('/api/workshops', payload)
      .pipe(tap((response) => {
        const now = this.auth.session();
        if (!initial || !now || !isSameDevice(initial, now) || response.session.user.id !== initial.user.id) {
          throw new Error('Workshop session changed');
        }
        this.auth.applySession(response.session);
      }));
  }

  getWorkshop(workshopId: string): Observable<WorkshopDto> {
    return this.http.get<WorkshopDto>(`/api/workshops/${workshopId}`);
  }

  /** The API replaces the whole profile, so callers send the current values with their change. */
  updateWorkshop(
    workshop: WorkshopDto,
    changes: Partial<Pick<WorkshopDto, 'jobAgeingDays'>>,
  ): Observable<WorkshopDto> {
    return this.http.patch<WorkshopDto>(`/api/workshops/${workshop.id}`, {
      name: workshop.name,
      phone: workshop.phone,
      address: workshop.address,
      timeZone: workshop.timeZone,
      documentLanguage: workshop.documentLanguage,
      jobAgeingDays: changes.jobAgeingDays ?? workshop.jobAgeingDays,
    });
  }

  listMembers(workshopId: string): Observable<readonly WorkshopMemberDto[]> {
    return this.http.get<readonly WorkshopMemberDto[]>(`/api/workshops/${workshopId}/members`);
  }

  changeMemberRole(workshopId: string, memberId: string, role: WorkshopRole): Observable<WorkshopMemberDto> {
    return this.http.patch<WorkshopMemberDto>(`/api/workshops/${workshopId}/members/${memberId}`, { role });
  }

  removeMember(workshopId: string, memberId: string): Observable<void> {
    return this.http.delete(`/api/workshops/${workshopId}/members/${memberId}`).pipe(map(() => undefined));
  }

  inviteStaff(workshopId: string, email: string, role: WorkshopRole): Observable<StaffInvitationDto> {
    return this.http.post<StaffInvitationDto>(`/api/workshops/${workshopId}/invitations`, { email, role });
  }

  withdraw(workshopId: string, id: string): Observable<void> {
    return this.http.delete<void>(`/api/workshops/${workshopId}/invitations/${id}`);
  }

  listInvitations(workshopId: string): Observable<readonly StaffInvitationDto[]> {
    return this.http.get<readonly StaffInvitationDto[]>(`/api/workshops/${workshopId}/invitations`);
  }
}

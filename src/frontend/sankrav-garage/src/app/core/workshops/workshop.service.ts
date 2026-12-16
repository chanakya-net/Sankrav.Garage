import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type {
  CreateWorkshopResponse,
  StaffInvitationDto,
  WorkshopMemberDto,
  WorkshopRole,
} from '../api/garage.contracts';
import { AuthService } from '../auth/auth.service';

export interface CreateWorkshopPayload {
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

  async createWorkshop(payload: CreateWorkshopPayload): Promise<CreateWorkshopResponse> {
    const response = await firstValueFrom(this.http.post<CreateWorkshopResponse>('/api/workshops', payload));
    this.auth.applySession(response.session);
    return response;
  }

  async listMembers(workshopId: string): Promise<readonly WorkshopMemberDto[]> {
    return firstValueFrom(this.http.get<readonly WorkshopMemberDto[]>(`/api/workshops/${workshopId}/members`));
  }

  async changeMemberRole(workshopId: string, memberId: string, role: WorkshopRole): Promise<WorkshopMemberDto> {
    return firstValueFrom(
      this.http.patch<WorkshopMemberDto>(`/api/workshops/${workshopId}/members/${memberId}`, { role }),
    );
  }

  async removeMember(workshopId: string, memberId: string): Promise<void> {
    await firstValueFrom(this.http.delete(`/api/workshops/${workshopId}/members/${memberId}`));
  }

  async inviteStaff(workshopId: string, email: string, role: WorkshopRole): Promise<StaffInvitationDto> {
    return firstValueFrom(
      this.http.post<StaffInvitationDto>(`/api/workshops/${workshopId}/invitations`, { email, role }),
    );
  }

  async listInvitations(workshopId: string): Promise<readonly StaffInvitationDto[]> {
    return firstValueFrom(
      this.http.get<readonly StaffInvitationDto[]>(`/api/workshops/${workshopId}/invitations`),
    );
  }
}

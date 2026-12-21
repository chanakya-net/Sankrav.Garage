export type WorkshopRole = 'Owner' | 'Manager' | 'Adviser' | 'Mechanic';

export type MembershipStatus = 'Active' | 'Removed';

export interface StaffUserDto {
  readonly id: string;
  readonly displayName: string;
  readonly email: string | null;
  readonly phone: string | null;
  readonly emailVerified: boolean;
}

export interface WorkshopSummaryDto {
  readonly workshopId: string;
  readonly name: string;
  readonly role: WorkshopRole;
  readonly memberId: string;
  readonly timeZone?: string | null;
}

export interface AuthSessionResponse {
  /** Verified MFA evidence on this session. Never use this to infer a role. */
  readonly ownerVerified?: boolean;
  readonly signOutToken?: string;
  readonly familyId?: string;
  readonly accessToken: string;
  readonly refreshToken: string;
  readonly expiresAt: string;
  readonly refreshTokenExpiresAt?: string;
  readonly sessionId?: string | null;
  readonly user: StaffUserDto;
  readonly activeWorkshop: WorkshopSummaryDto | null;
  readonly workshops: readonly WorkshopSummaryDto[];
}

export interface WorkshopDto {
  readonly id: string;
  readonly name: string;
  readonly phone: string;
  readonly address: string;
  readonly timeZone: string;
  readonly documentLanguage: string;
  /** Days a job may stay open before managers see the ageing alert (default 7). */
  readonly jobAgeingDays: number;
  readonly createdAt: string;
}

export interface CreateWorkshopResponse {
  readonly workshop: WorkshopDto;
  readonly session: AuthSessionResponse;
}

export interface WorkshopMemberDto {
  readonly memberId: string;
  readonly staffUserId: string;
  readonly displayName: string;
  readonly email: string | null;
  readonly phone: string | null;
  readonly role: WorkshopRole;
  readonly status: MembershipStatus;
  readonly createdAt: string;
  readonly removedAt: string | null;
}

export interface StaffInvitationDto {
  readonly id: string;
  readonly workshopId: string;
  readonly maskedEmail: string;
  readonly deliveryState: string;
  readonly role: WorkshopRole;
  readonly expiresAt: string;
  readonly acceptedAt: string | null;
  readonly revokedAt: string | null;
  readonly createdAt: string;
}

export interface ProblemErrorResponse {
  readonly status?: number;
  readonly code?: string;
  readonly title?: string;
  readonly traceId?: string;
  /** Field errors as the API sends them (PublicFieldError). */
  readonly errors?: readonly { readonly code: string; readonly description: string }[];
}

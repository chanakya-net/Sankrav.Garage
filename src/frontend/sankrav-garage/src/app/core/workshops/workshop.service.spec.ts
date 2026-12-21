import { firstValueFrom } from 'rxjs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { CreateWorkshopResponse } from '../api/garage.contracts';
import { AuthService } from '../auth/auth.service';
import { WorkshopService } from './workshop.service';

describe('WorkshopService', () => {
  let service: WorkshopService;
  let auth: AuthService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(WorkshopService);
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
  });

  it('creates workshop and updates session, and manages members & invitations', async () => {
    const response: CreateWorkshopResponse = {
      workshop: {
        id: 'w1',
        name: 'Apex',
        phone: '999',
        address: 'Road 1',
        timeZone: 'Asia/Kolkata',
        documentLanguage: 'en-IN',
        jobAgeingDays: 7,
        createdAt: '2026-12-16T00:00:00Z',
      },
      session: {
        accessToken: 'jwt-w1',
        refreshToken: 'ref-w1',
        expiresAt: '2026-12-16T18:00:00Z',
        user: { id: 'u1', displayName: 'Asha', email: 'asha@g.in', phone: null, emailVerified: true },
        activeWorkshop: { workshopId: 'w1', name: 'Apex', role: 'Owner', memberId: 'm1' },
        workshops: [{ workshopId: 'w1', name: 'Apex', role: 'Owner', memberId: 'm1' }],
      },
    };

    auth.applySession({ ...response.session, ownerVerified: true, activeWorkshop: null, workshops: [] });
    const createPromise = firstValueFrom(service.createWorkshop({ name: 'Apex', phone: '999', address: 'Road 1' }));
    http.expectOne('/api/workshops').flush(response);
    await createPromise;
    expect(auth.activeWorkshop()?.workshopId).toBe('w1');

    const membersPromise = firstValueFrom(service.listMembers('w1'));
    http.expectOne('/api/workshops/w1/members').flush([]);
    expect(await membersPromise).toEqual([]);

    const rolePromise = firstValueFrom(service.changeMemberRole('w1', 'm2', 'Adviser'));
    const roleReq = http.expectOne('/api/workshops/w1/members/m2');
    expect(roleReq.request.method).toBe('PATCH');
    roleReq.flush({ memberId: 'm2', role: 'Adviser' });
    expect((await rolePromise).role).toBe('Adviser');

    const removePromise = firstValueFrom(service.removeMember('w1', 'm2'));
    const delReq = http.expectOne('/api/workshops/w1/members/m2');
    expect(delReq.request.method).toBe('DELETE');
    delReq.flush(null);
    await removePromise;

    const invitePromise = firstValueFrom(service.inviteStaff('w1', 'ravi@g.in', 'Mechanic'));
    http.expectOne('/api/workshops/w1/invitations').flush({ id: 'i1', email: 'ravi@g.in', role: 'Mechanic' });
    expect((await invitePromise).id).toBe('i1');

    const previous = { ...response.session, familyId: 'before' };
    auth.applySession(previous);
    const stale = firstValueFrom(service.createWorkshop({ name: 'Another', address: 'Second', phone: '222' }));
    auth.applySession({ ...response.session, familyId: 'after' });
    http.expectOne('/api/workshops').flush(response);
    await expect(stale).rejects.toThrow();
    expect(auth.session()?.familyId).toBe('after');

    const listInvPromise = firstValueFrom(service.listInvitations('w1'));
    http.expectOne('/api/workshops/w1/invitations').flush([]);
    expect(await listInvPromise).toEqual([]);
  });
});

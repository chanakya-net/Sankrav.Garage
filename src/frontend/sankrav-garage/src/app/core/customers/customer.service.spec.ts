import { firstValueFrom } from 'rxjs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { CustomerDto } from '../api/jobs.contracts';
import { CustomerService } from './customer.service';

const SHARED_PHONE: CustomerDto[] = [
  {
    id: 'c1',
    name: 'Ravi Kumar',
    phone: '+91 98470 12345',
    email: 'ravi@example.com',
    createdAt: '2026-12-01T00:00:00Z',
    vehicles: [{ id: 'v1', customerId: 'c1', registrationNumber: 'KL07AB1234', makeModel: 'Swift', lastOdometerKm: 42000 }],
  },
  {
    id: 'c2',
    name: 'Meera Kumar',
    phone: '+91 98470 12345',
    email: null,
    createdAt: '2026-12-02T00:00:00Z',
    vehicles: [{ id: 'v2', customerId: 'c2', registrationNumber: 'KL07CD5678', makeModel: null, lastOdometerKm: null }],
  },
];

describe('CustomerService', () => {
  let service: CustomerService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(CustomerService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('searches by term and returns shared-phone customers separately with their vehicles', async () => {
    const pending = firstValueFrom(service.search('  98470 '));
    const req = http.expectOne((r) => r.url === '/api/customers');
    expect(req.request.method).toBe('GET');
    expect(req.request.params.get('search')).toBe('98470');
    req.flush(SHARED_PHONE);
    const found = await pending;
    expect(found.map((c) => c.id)).toEqual(['c1', 'c2']);
    expect(found[0].vehicles[0].registrationNumber).toBe('KL07AB1234');
  });

  it('skips the request for a blank search', async () => {
    expect(await firstValueFrom(service.search('   '))).toEqual([]);
  });

  it('creates and updates customers and vehicles', async () => {
    const created = firstValueFrom(service.create({ name: 'Anu', phone: '9847012345', messagesAllowed: true }));
    const createReq = http.expectOne('/api/customers');
    expect(createReq.request.method).toBe('POST');
    expect(createReq.request.body).toEqual({ name: 'Anu', phone: '9847012345', messagesAllowed: true });
    createReq.flush({ ...SHARED_PHONE[0], id: 'c3', vehicles: [] }, { status: 201, statusText: 'Created' });
    expect((await created).id).toBe('c3');

    const updated = firstValueFrom(service.update('c3', { name: 'Anu M', phone: '9847012345', messagesAllowed: false }));
    const updateReq = http.expectOne('/api/customers/c3');
    expect(updateReq.request.method).toBe('PATCH');
    expect(updateReq.request.body).toEqual({ name: 'Anu M', phone: '9847012345', messagesAllowed: false });
    updateReq.flush({ ...SHARED_PHONE[0], id: 'c3', name: 'Anu M' });
    expect((await updated).name).toBe('Anu M');

    const vehicle = firstValueFrom(service.addVehicle({ customerId: 'c3', registrationNumber: 'KL01Z9', makeModel: null }));
    const vehicleReq = http.expectOne('/api/vehicles');
    expect(vehicleReq.request.method).toBe('POST');
    vehicleReq.flush({ id: 'v9', customerId: 'c3', registrationNumber: 'KL01Z9', makeModel: null, lastOdometerKm: null });
    expect((await vehicle).id).toBe('v9');

    const moved = firstValueFrom(service.updateVehicle('v9', { customerId: 'c1', registrationNumber: 'KL01Z9' }));
    const moveReq = http.expectOne('/api/vehicles/v9');
    expect(moveReq.request.method).toBe('PATCH');
    moveReq.flush({ id: 'v9', customerId: 'c1', registrationNumber: 'KL01Z9', makeModel: null, lastOdometerKm: null });
    expect((await moved).customerId).toBe('c1');
  });
});

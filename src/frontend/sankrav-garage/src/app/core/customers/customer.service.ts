import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { type Observable, of } from 'rxjs';
import type {
  CreateCustomerRequest,
  CreateVehicleRequest,
  CustomerDto,
  VehicleDto,
} from '../api/jobs.contracts';

@Injectable({ providedIn: 'root' })
export class CustomerService {
  private readonly http = inject(HttpClient);

  /** Name, phone digits or partial registration. Blank terms return no matches without a request. */
  search(term: string): Observable<readonly CustomerDto[]> {
    const trimmed = term.trim();
    if (!trimmed) {
      return of([]);
    }
    const params = new HttpParams().set('search', trimmed);
    return this.http.get<readonly CustomerDto[]>('/api/customers', { params });
  }

  get(customerId: string): Observable<CustomerDto> {
    return this.http.get<CustomerDto>(`/api/customers/${customerId}`);
  }

  /** Never merges: two customers may share a phone. Callers show phone matches before creating. */
  create(request: CreateCustomerRequest): Observable<CustomerDto> {
    return this.http.post<CustomerDto>('/api/customers', request);
  }

  update(customerId: string, request: CreateCustomerRequest): Observable<CustomerDto> {
    return this.http.patch<CustomerDto>(`/api/customers/${customerId}`, request);
  }

  addVehicle(request: CreateVehicleRequest): Observable<VehicleDto> {
    return this.http.post<VehicleDto>('/api/vehicles', request);
  }

  updateVehicle(vehicleId: string, request: CreateVehicleRequest): Observable<VehicleDto> {
    return this.http.patch<VehicleDto>(`/api/vehicles/${vehicleId}`, request);
  }
}

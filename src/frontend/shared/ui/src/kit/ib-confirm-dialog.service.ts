import { Injectable, signal } from '@angular/core';

export interface IbConfirmRequest {
  title: string;
  message: string;
  confirmLabel: string;
  cancelLabel: string;
  tone?: 'primary' | 'danger';
  closeLabel?: string;
}

interface ActiveConfirm extends IbConfirmRequest {
  resolve: (confirmed: boolean) => void;
}

@Injectable({ providedIn: 'root' })
export class IbConfirmService {
  private readonly activeSignal = signal<ActiveConfirm | null>(null);
  readonly active = this.activeSignal.asReadonly();

  confirm(request: IbConfirmRequest): Promise<boolean> {
    const existing = this.activeSignal();
    if (existing) {
      existing.resolve(false);
    }
    return new Promise<boolean>((resolve) => {
      this.activeSignal.set({ ...request, resolve });
    });
  }

  respond(confirmed: boolean): void {
    const current = this.activeSignal();
    if (!current) {
      return;
    }
    this.activeSignal.set(null);
    current.resolve(confirmed);
  }
}

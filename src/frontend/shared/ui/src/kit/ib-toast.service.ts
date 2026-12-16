import { Injectable, signal } from '@angular/core';

export type IbToastTone = 'info' | 'success' | 'warn' | 'danger';

export interface IbToastAction {
  readonly label: string;
  readonly onClick: () => void;
}

export interface IbToastMessage {
  id: number;
  tone: IbToastTone;
  title: string;
  detail?: string;
  action?: IbToastAction;
}

@Injectable({ providedIn: 'root' })
export class IbToastService {
  private nextId = 0;
  private readonly messagesSignal = signal<readonly IbToastMessage[]>([]);

  readonly messages = this.messagesSignal.asReadonly();

  show(
    tone: IbToastTone,
    title: string,
    detail?: string,
    durationMs = 4500,
    action?: IbToastAction,
  ): number {
    const id = ++this.nextId;
    this.messagesSignal.update((current) => [
      ...current,
      { id, tone, title, detail, ...(action ? { action } : {}) },
    ]);
    if (durationMs > 0) {
      setTimeout(() => this.dismiss(id), durationMs);
    }
    return id;
  }

  dismiss(id: number): void {
    this.messagesSignal.update((current) => current.filter((item) => item.id !== id));
  }

  clear(): void {
    this.messagesSignal.set([]);
  }
}

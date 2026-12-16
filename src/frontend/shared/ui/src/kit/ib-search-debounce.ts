import { DestroyRef, inject } from '@angular/core';

/** One pending typed query per control. Clearing and initial browsing stay immediate. */
export class IbSearchDebounce {
  private timer?: ReturnType<typeof setTimeout>;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.cancel());
  }

  schedule(query: string, search: () => void): void {
    this.cancel();
    if (!query.trim()) {
      search();
      return;
    }
    this.timer = setTimeout(() => {
      this.timer = undefined;
      search();
    }, 200);
  }

  cancel(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
  }
}

import { HttpErrorResponse } from '@angular/common/http';
import type { TranslocoService } from '@jsverse/transloco';
import type { ProblemErrorResponse } from './garage.contracts';

export function extractProblemMessage(
  err: unknown,
  transloco: TranslocoService,
  unauthorizedKey?: string,
): string {
  if (err instanceof HttpErrorResponse) {
    const problem = err.error as ProblemErrorResponse | null;
    if (problem?.title) {
      return problem.title;
    }
    if (unauthorizedKey && err.status === 401) {
      return transloco.translate(unauthorizedKey);
    }
  }
  return transloco.translate('errors.generic');
}

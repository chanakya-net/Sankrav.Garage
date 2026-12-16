import { HttpErrorResponse } from '@angular/common/http';
import type { TranslocoService } from '@jsverse/transloco';
import type { ProblemErrorResponse } from './garage.contracts';

export function extractProblemCode(err: unknown): string | null {
  if (err instanceof HttpErrorResponse) {
    const problem = err.error as ProblemErrorResponse | null;
    if (typeof problem?.code === 'string' && problem.code.trim().length > 0) {
      return problem.code.trim();
    }
  }
  return null;
}

export function extractProblemMessage(
  err: unknown,
  transloco: TranslocoService,
  unauthorizedKey?: string,
): string {
  if (err instanceof HttpErrorResponse) {
    const code = extractProblemCode(err);
    if (code) {
      const codeKey = `errors.codes.${code.replaceAll('.', '_')}`;
      const translated = transloco.translate(codeKey);
      if (translated && translated !== codeKey) {
        return translated;
      }
    }

    if (unauthorizedKey && err.status === 401) {
      return transloco.translate(unauthorizedKey);
    }

    const problem = err.error as ProblemErrorResponse | null;
    if (problem?.title) {
      return problem.title;
    }
  }
  return transloco.translate('errors.generic');
}

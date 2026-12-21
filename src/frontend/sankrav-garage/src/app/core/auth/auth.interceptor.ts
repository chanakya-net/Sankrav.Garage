import { HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, defer, from, retry, switchMap, throwError, timer } from 'rxjs';
import { NGSW_BYPASS_HEADER, isApiUrl } from '../service-worker/service-worker-bypass';
import { extractProblemCode } from '../api/problem-error';
import { AuthService } from './auth.service';
import { isSameDevice } from './session-record';

const PUBLIC = /^\/api\/(?:identity\/|auth\/(?:refresh|sign-out)$)/;

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!isApiUrl(req.url)) {
    return next(req);
  }
  const bypass = { [NGSW_BYPASS_HEADER]: 'true' };
  if (PUBLIC.test(new URL(req.url, location.origin).pathname)) {
    return next(req.clone({ setHeaders: bypass }));
  }

  const auth = inject(AuthService);
  const router = inject(Router);
  const initial = auth.session();
  const stillHere = () => {
    const now = auth.session();
    return initial === now || (!!now && !!initial && isSameDevice(now, initial) &&
      now.activeWorkshop?.workshopId === initial.activeWorkshop?.workshopId);
  };
  const send = () => {
    // A retry after a pause must use the latest token from the same session family.
    return defer(() => {
      const headers: Record<string, string> = { ...bypass };
      const token = auth.getAccessToken();
      if (token && !req.headers.has('Authorization')) {
        headers['Authorization'] = 'Bearer ' + token;
      }
      return next(req.clone({ setHeaders: headers }));
    }).pipe(
      retry({
        count: 4,
        delay: (error: unknown, count) => {
          if (!(error instanceof HttpErrorResponse) || error.status !== 503 || !initial || !stillHere()) {
            return throwError(() => error);
          }
          const code = extractProblemCode(error);
          if (code && code !== 'Identity.Unavailable') return throwError(() => error);
          const delay = auth.pause(error, count);
          // A write may already have taken effect. Retry reads here and let the outbox own idempotent writes.
          if (req.method !== 'GET') {
            return throwError(() => error);
          }
          return timer(delay).pipe(switchMap(() => stillHere() ? [true] : throwError(() => error)));
        },
      }),
    );
  };
  const reject = (err: unknown) => {
    if (err instanceof HttpErrorResponse && err.status === 401 && stillHere()) {
      auth.clearLocalState();
      void router.navigateByUrl('/sign-in', { replaceUrl: true });
    }
    return throwError(() => err);
  };
  return send().pipe(
    catchError((err: unknown) => {
      if (!(err instanceof HttpErrorResponse) || err.status !== 401 || !stillHere()) {
        return throwError(() => err);
      }
      if (!auth.hasRefreshToken()) {
        return reject(err);
      }
      return from(auth.refresh()).pipe(
        switchMap((refreshed) => {
          if (!refreshed || !stillHere()) {
            if (!auth.session()) {
              void router.navigateByUrl('/sign-in', { replaceUrl: true });
            }
            return throwError(() => err);
          }
          return send().pipe(catchError(reject));
        }),
      );
    }),
  );
};

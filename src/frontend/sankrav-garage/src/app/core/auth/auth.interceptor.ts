import { HttpContextToken, HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, from, switchMap, throwError } from 'rxjs';
import { NGSW_BYPASS_HEADER, isApiUrl } from '../service-worker/service-worker-bypass';
import { AuthService } from './auth.service';

const REFRESH_ATTEMPTED = new HttpContextToken<boolean>(() => false);

function isRefreshExcluded(url: string): boolean {
  return url.includes('/api/auth/') || url.includes('/api/invitations/');
}

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!isApiUrl(req.url)) {
    return next(req);
  }

  const auth = inject(AuthService);
  const router = inject(Router);
  const sessionAtRequest = auth.session();
  const token = auth.getAccessToken();

  const headers: Record<string, string> = { [NGSW_BYPASS_HEADER]: 'true' };
  if (token && !req.headers.has('Authorization')) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  const decorated = req.clone({ setHeaders: headers });
  return next(decorated).pipe(
    catchError((err: unknown) => {
      if (!(err instanceof HttpErrorResponse) || err.status !== 401 || isRefreshExcluded(req.url)) {
        return throwError(() => err);
      }

      if (req.context.get(REFRESH_ATTEMPTED) || !auth.hasRefreshToken()) {
        auth.clearLocalState();
        void router.navigateByUrl('/sign-in', { replaceUrl: true });
        return throwError(() => err);
      }

      return from(auth.refresh()).pipe(
        switchMap((refreshed) => {
          if (!refreshed) {
            // Preserve the session on transient network blips (AuthService keeps sessionSignal non-null).
            if (auth.session() === null) {
              void router.navigateByUrl('/sign-in', { replaceUrl: true });
            }
            return throwError(() => err);
          }

          if (
            refreshed.user.id !== (sessionAtRequest?.user.id ?? null) ||
            (refreshed.activeWorkshop?.workshopId ?? null) !== (sessionAtRequest?.activeWorkshop?.workshopId ?? null)
          ) {
            return throwError(() => err);
          }

          const retried = req.clone({
            setHeaders: {
              [NGSW_BYPASS_HEADER]: 'true',
              Authorization: `Bearer ${refreshed.accessToken}`,
            },
            context: req.context.set(REFRESH_ATTEMPTED, true),
          });
          return next(retried);
        }),
      );
    }),
  );
};

import { HttpContextToken, HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, from, switchMap, throwError } from 'rxjs';
import { NGSW_BYPASS_HEADER, isApiUrl } from '../service-worker/service-worker-bypass';
import { AuthService } from './auth.service';

const REFRESH_ATTEMPTED = new HttpContextToken<boolean>(() => false);

const PUBLIC_AUTH_PATHS = [
  '/api/auth/register',
  '/api/auth/verify-email',
  '/api/auth/resend-verification',
  '/api/auth/sign-in',
  '/api/auth/refresh',
  '/api/auth/sign-out',
  '/api/auth/password-reset',
];

function isRefreshExcluded(url: string): boolean {
  return PUBLIC_AUTH_PATHS.some((path) => url.includes(path));
}

function isInvitationAccept(url: string): boolean {
  return url.includes('/api/invitations/accept');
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

      if (isInvitationAccept(req.url) && !auth.hasRefreshToken()) {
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
            if (auth.session() === null && !isInvitationAccept(req.url)) {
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
          return next(retried).pipe(
            catchError((retryErr: unknown) => {
              if (retryErr instanceof HttpErrorResponse && retryErr.status === 401 && !isInvitationAccept(req.url)) {
                auth.clearLocalState();
                void router.navigateByUrl('/sign-in', { replaceUrl: true });
              }
              return throwError(() => retryErr);
            }),
          );
        }),
      );
    }),
  );
};

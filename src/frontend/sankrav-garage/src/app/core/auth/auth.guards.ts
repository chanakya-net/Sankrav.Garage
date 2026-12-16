import { inject } from '@angular/core';
import { type CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

async function ensureAuthenticated(auth: AuthService): Promise<boolean> {
  if (auth.isAuthenticated()) {
    return true;
  }
  return auth.bootstrapSession();
}

export const authGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  return (await ensureAuthenticated(auth)) ? true : router.createUrlTree(['/sign-in']);
};

export const workshopRequiredGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return router.createUrlTree(['/sign-in']);
  }
  return auth.activeWorkshop() ? true : router.createUrlTree(['/workshop-setup']);
};

export const ownerGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return router.createUrlTree(['/sign-in']);
  }
  return auth.isOwner() ? true : router.createUrlTree(['/app/jobs']);
};

export const guestGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return true;
  }
  return router.createUrlTree([auth.activeWorkshop() ? '/app/jobs' : '/workshop-setup']);
};

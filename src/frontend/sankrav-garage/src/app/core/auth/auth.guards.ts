import { inject } from '@angular/core';
import { type CanActivateFn, Router } from '@angular/router';
import { isDeskRole } from './workshop-roles';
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
  return auth.activeWorkshop() ? true : router.createUrlTree([home(auth)]);
};

export const ownerGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return router.createUrlTree(['/sign-in']);
  }
  return auth.isOwner() ? true : router.createUrlTree(['/app/jobs']);
};

/** Opening jobs is desk work: Owner, Manager and Adviser. Mechanics go back to the job book. */
export const deskRoleGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return router.createUrlTree(['/sign-in']);
  }
  return isDeskRole(auth.activeWorkshop()?.role) ? true : router.createUrlTree(['/app/jobs']);
};

export const guestGuard: CanActivateFn = async (route) => {
  if (route.queryParamMap?.has('complete') || route.queryParamMap?.has('error')) return true;
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!(await ensureAuthenticated(auth))) {
    return true;
  }
  return router.createUrlTree([home(auth)]);
};

function home(auth: AuthService): string {
  if (auth.activeWorkshop()) return '/app/jobs';
  return auth.workshops().length ? '/choose-workshop' : '/workshop-setup';
};

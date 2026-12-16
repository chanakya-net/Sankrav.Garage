import type { Routes } from '@angular/router';
import { authGuard, deskRoleGuard, guestGuard, ownerGuard, workshopRequiredGuard } from './core/auth/auth.guards';
import { AppShellComponent } from './features/shell/app-shell.component';

// Sign-in, sign-up and setup screens are loaded on first visit, so a signed-in person never downloads them.
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'sign-in' },
  {
    path: 'sign-in',
    canActivate: [guestGuard],
    loadComponent: () => import('./features/auth/sign-in.component').then((m) => m.SignInComponent),
  },
  {
    path: 'sign-up',
    canActivate: [guestGuard],
    loadComponent: () => import('./features/auth/sign-up.component').then((m) => m.SignUpComponent),
  },
  {
    path: 'password-reset',
    loadComponent: () => import('./features/auth/password-reset.component').then((m) => m.PasswordResetComponent),
  },
  {
    path: 'accept-invitation',
    loadComponent: () =>
      import('./features/auth/accept-invitation.component').then((m) => m.AcceptInvitationComponent),
  },
  {
    path: 'workshop-setup',
    canActivate: [authGuard],
    loadComponent: () => import('./features/workshops/workshop-setup.component').then((m) => m.WorkshopSetupComponent),
  },
  {
    path: 'app',
    component: AppShellComponent,
    canActivate: [workshopRequiredGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'jobs' },
      {
        path: 'jobs',
        loadComponent: () => import('./features/jobs/job-book.component').then((m) => m.JobBookComponent),
      },
      {
        path: 'jobs/new',
        canActivate: [deskRoleGuard],
        loadComponent: () => import('./features/jobs/intake/job-intake.component').then((m) => m.JobIntakeComponent),
      },
      {
        path: 'jobs/:id',
        loadComponent: () => import('./features/jobs/detail/job-detail.component').then((m) => m.JobDetailComponent),
      },
      {
        path: 'staff',
        canActivate: [ownerGuard],
        loadComponent: () => import('./features/staff/staff-list.component').then((m) => m.StaffListComponent),
      },
    ],
  },
  { path: '**', redirectTo: 'sign-in' },
];

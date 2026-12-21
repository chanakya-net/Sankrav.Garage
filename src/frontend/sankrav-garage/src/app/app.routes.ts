import type { Routes } from '@angular/router';
import { authGuard, deskRoleGuard, guestGuard, ownerGuard, workshopRequiredGuard } from './core/auth/auth.guards';

const signIn = () => import('./features/auth/sign-in.component').then((m) => m.SignInComponent);

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'sign-in' },
  { path: 'sign-in', canActivate: [guestGuard], loadComponent: signIn },
  { path: 'auth/logout-callback', redirectTo: 'sign-in' },
  { path: 'join', loadComponent: signIn },
  { path: 'two-step', loadComponent: signIn },
  { path: 'app-sign-in', loadComponent: signIn },
  { path: 'app-return/:channel', loadComponent: signIn },
  { path: 'app-open/:channel', loadComponent: signIn },
  { path: 'choose-workshop', canActivate: [authGuard], loadComponent: signIn },
  {
    path: 'workshop-setup',
    canActivate: [authGuard],
    loadComponent: () => import('./features/workshops/workshop-setup.component').then((m) => m.WorkshopSetupComponent),
  },
  {
    path: 'app',
    loadComponent: () => import('./features/shell/app-shell.component').then((m) => m.AppShellComponent),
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

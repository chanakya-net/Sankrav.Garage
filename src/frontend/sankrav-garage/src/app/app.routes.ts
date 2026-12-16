import type { Routes } from '@angular/router';
import { authGuard, guestGuard, ownerGuard, workshopRequiredGuard } from './core/auth/auth.guards';
import { AcceptInvitationComponent } from './features/auth/accept-invitation.component';
import { PasswordResetComponent } from './features/auth/password-reset.component';
import { SignInComponent } from './features/auth/sign-in.component';
import { SignUpComponent } from './features/auth/sign-up.component';
import { JobBookComponent } from './features/jobs/job-book.component';
import { AppShellComponent } from './features/shell/app-shell.component';
import { StaffListComponent } from './features/staff/staff-list.component';
import { WorkshopSetupComponent } from './features/workshops/workshop-setup.component';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'sign-in' },
  { path: 'sign-in', component: SignInComponent, canActivate: [guestGuard] },
  { path: 'sign-up', component: SignUpComponent, canActivate: [guestGuard] },
  { path: 'password-reset', component: PasswordResetComponent },
  { path: 'accept-invitation', component: AcceptInvitationComponent },
  { path: 'workshop-setup', component: WorkshopSetupComponent, canActivate: [authGuard] },
  {
    path: 'app',
    component: AppShellComponent,
    canActivate: [workshopRequiredGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'jobs' },
      { path: 'jobs', component: JobBookComponent },
      { path: 'staff', component: StaffListComponent, canActivate: [ownerGuard] },
    ],
  },
  { path: '**', redirectTo: 'sign-in' },
];

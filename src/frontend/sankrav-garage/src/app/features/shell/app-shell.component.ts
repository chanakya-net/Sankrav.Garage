import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import {
  LucideClipboardList,
  LucideLogOut,
  LucideSlidersHorizontal,
  LucideUsers,
  LucideX,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbSelectComponent,
  type IbSelectOption,
  IbThemeToggleComponent,
} from '@sankrav.garage/ui';
import { AuthService } from '../../core/auth/auth.service';
import { LanguageSwitcherComponent } from '../../shared/language-switcher.component';

@Component({
  selector: 'app-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    TranslocoPipe,
    IbButtonDirective,
    IbSelectComponent,
    IbThemeToggleComponent,
    LucideClipboardList,
    LucideUsers,
    LucideLogOut,
    LucideSlidersHorizontal,
    LucideX,
    LanguageSwitcherComponent,
  ],
  templateUrl: './app-shell.component.html',
})
export class AppShellComponent {
  protected readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  protected readonly mobileMenuOpen = signal(false);

  protected readonly workshopOptions = computed<readonly IbSelectOption<string>[]>(() =>
    this.auth.workshops().map((ws) => ({ label: ws.name, value: ws.workshopId })),
  );

  protected toggleMobileMenu(): void {
    this.mobileMenuOpen.update((open) => !open);
  }

  protected async signOut(): Promise<void> {
    this.mobileMenuOpen.set(false);
    await this.auth.signOut();
  }

  protected async onSelectWorkshop(workshopId: string): Promise<void> {
    if (workshopId && workshopId !== this.auth.activeWorkshop()?.workshopId) {
      this.mobileMenuOpen.set(false);
      // Leave the current page first: intake drafts, open jobs and owner-only pages belong to the old
      // workshop and must not load again with the new one's role.
      await this.router.navigate(['/app/jobs']);
      await this.auth.refresh(workshopId);
    }
  }
}

import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbThemeToggleComponent } from '@sankrav.garage/ui';
import { LanguageSwitcherComponent } from './language-switcher.component';

@Component({
  selector: 'app-auth-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbThemeToggleComponent, LanguageSwitcherComponent],
  templateUrl: './auth-layout.component.html',
})
export class AuthLayoutComponent {
  readonly loading = input(false);
}

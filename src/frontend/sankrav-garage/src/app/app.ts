import { AuthService } from './core/auth/auth.service';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { IbConfirmHostComponent, IbToastHostComponent } from '@sankrav.garage/ui';

@Component({
  imports: [RouterOutlet, TranslocoPipe, IbConfirmHostComponent, IbToastHostComponent],
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './app.scss',
  templateUrl: './app.html',
})
export class App {
  protected readonly auth = inject(AuthService);
}

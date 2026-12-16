import { ChangeDetectionStrategy, Component, inject, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideMapPin, LucideTrash2, LucideTriangleAlert } from '@lucide/angular';
import { IbButtonDirective, IbDialogComponent } from '@sankrav.garage/ui';
import type { JobPhotoDto } from '../../../core/api/photos.contracts';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopTime } from '../../../core/jobs/job-presentation';
import { mapLink } from '../../../core/photos/photo.service';

/** One saved photo, full size, with its evidence: when and where it was taken and by whom. */
@Component({
  selector: 'app-photo-viewer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslocoPipe, IbDialogComponent, IbButtonDirective, LucideMapPin, LucideTrash2, LucideTriangleAlert],
  templateUrl: './photo-viewer.component.html',
})
export class PhotoViewerComponent {
  private readonly localization = inject(LocalizationService);

  readonly photo = input<JobPhotoDto | null>(null);
  readonly timeZone = input.required<string>();
  readonly canRemove = input(false);
  readonly busy = input(false);
  readonly closed = output<void>();
  readonly removeRequested = output<JobPhotoDto>();
  readonly linkBroken = output<void>();

  protected time(value: string): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.timeZone());
  }

  protected map(photo: JobPhotoDto): string {
    return mapLink(photo.latitude ?? 0, photo.longitude ?? 0);
  }
}

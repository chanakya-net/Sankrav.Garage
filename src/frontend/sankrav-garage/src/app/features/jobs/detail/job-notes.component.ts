import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { LucideClock, LucideRotateCcw, LucideStickyNote, LucideTrash2, LucideTriangleAlert } from '@lucide/angular';
import { IbButtonDirective, IbErrorBannerComponent } from '@sankrav.garage/ui';
import type { JobNoteDto } from '../../../core/api/jobs.contracts';
import { LocalizationService } from '../../../core/i18n/localization.service';
import { formatWorkshopTime } from '../../../core/jobs/job-presentation';
import type { NoteOutboxItem } from '../../../core/outbox/outbox.model';
import { OutboxService } from '../../../core/outbox/outbox.service';
import { JobDetailStore } from './job-detail.store';

/** Notes never carry a revision: two phones can add notes to one job at the same moment. */
@Component({
  selector: 'app-job-notes',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    LucideStickyNote,
    LucideClock,
    LucideRotateCcw,
    LucideTrash2,
    LucideTriangleAlert,
  ],
  templateUrl: './job-notes.component.html',
})
export class JobNotesComponent {
  protected readonly store = inject(JobDetailStore);
  private readonly localization = inject(LocalizationService);
  protected readonly outbox = inject(OutboxService);

  readonly timeZone = input.required<string>();
  readonly notes = input<readonly JobNoteDto[]>([]);

  protected readonly body = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  /** The form group makes Angular handle the submit; a bare form would reload the page. */
  protected readonly noteForm = new FormGroup({ body: this.body });
  /** Notes on this phone that the server has not confirmed yet, newest first. */
  protected readonly localNotes = computed(() => {
    const jobId = this.store.job()?.id;
    const saved = new Set(this.notes().map((n) => n.id));
    return jobId
      ? this.outbox
          .forJob(jobId)
          .filter((item): item is NoteOutboxItem => item.kind === 'note' && !saved.has(item.id))
          .reverse()
      : [];
  });
  protected readonly sortedNotes = computed(() =>
    [...this.notes()].sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt)),
  );

  protected timeLabel(value: string): string {
    return formatWorkshopTime(value, this.localization.currentLanguage(), this.timeZone());
  }

  protected async addNote(): Promise<void> {
    if (await this.store.addNote(this.body.value)) {
      this.body.reset('');
    }
  }
}

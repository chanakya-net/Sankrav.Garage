import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  LucideCamera,
  LucideCheck,
  LucideClock,
  LucideImages,
  LucideLoaderCircle,
  LucideMapPin,
  LucideRotateCcw,
  LucideSkipForward,
  LucideTrash2,
  LucideTriangleAlert,
} from '@lucide/angular';
import {
  IbButtonDirective,
  IbConfirmService,
  IbErrorBannerComponent,
  IbSegmentedControlComponent,
  type IbSegmentedOption,
  IbToastService,
} from '@sankrav.garage/ui';
import type { JobPhotoDto } from '../../../core/api/photos.contracts';
import { LocalizationService } from '../../../core/i18n/localization.service';
import type { PhotoOutboxItem } from '../../../core/outbox/outbox.model';
import { OutboxService } from '../../../core/outbox/outbox.service';
import type { PhotoKind, PhotoSource } from '../../../core/photos/photo-evidence';
import type { AddPhotoOutcome } from '../../../core/outbox/outbox.service';
import { PhotoProcessor } from '../../../core/photos/photo-processor.service';
import { JobPhotosStore } from './job-photos.store';
import { OutboxThumbComponent } from './outbox-thumb.component';
import { PhotoViewerComponent } from './photo-viewer.component';

/** The intake prompts (plan 3.6): fuel gauge first, then the four sides, then any damage. All skippable. */
export const INTAKE_STEPS: readonly { readonly key: string; readonly kind: PhotoKind }[] = [
  { key: 'FuelGauge', kind: 'FuelGauge' },
  { key: 'Front', kind: 'Outside' },
  { key: 'Right', kind: 'Outside' },
  { key: 'Back', kind: 'Outside' },
  { key: 'Left', kind: 'Outside' },
  { key: 'Damage', kind: 'Damage' },
];

const KINDS: readonly PhotoKind[] = ['Outside', 'Damage', 'FuelGauge', 'Other'];

type Tile =
  | { readonly type: 'preparing'; readonly id: string }
  | { readonly type: 'local'; readonly item: PhotoOutboxItem; readonly uploading: boolean }
  | { readonly type: 'saved'; readonly photo: JobPhotoDto };

/**
 * Photos of one job. Capture uses the phone's own camera app (input capture), and each photo starts its
 * pipeline the moment the person taps OK. The person can leave this screen at any time; uploads continue.
 */
@Component({
  selector: 'app-job-photos',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    TranslocoPipe,
    IbButtonDirective,
    IbErrorBannerComponent,
    IbSegmentedControlComponent,
    LucideCamera,
    LucideCheck,
    LucideClock,
    LucideImages,
    LucideLoaderCircle,
    LucideMapPin,
    LucideRotateCcw,
    LucideSkipForward,
    LucideTrash2,
    LucideTriangleAlert,
    OutboxThumbComponent,
    PhotoViewerComponent,
  ],
  providers: [JobPhotosStore],
  templateUrl: './job-photos.component.html',
})
export class JobPhotosComponent {
  protected readonly store = inject(JobPhotosStore);
  protected readonly outbox = inject(OutboxService);
  protected readonly processor = inject(PhotoProcessor);
  private readonly transloco = inject(TranslocoService);
  private readonly localization = inject(LocalizationService);
  private readonly confirm = inject(IbConfirmService);
  private readonly toast = inject(IbToastService);

  readonly jobId = input.required<string>();
  readonly timeZone = input.required<string>();
  readonly canRemove = input(false);
  /** Started from intake: walk through the prompts. */
  readonly guided = input(false);
  readonly guidedDone = output<void>();

  protected readonly kind = signal<PhotoKind>('Outside');
  protected readonly step = signal(0);
  protected readonly steps = INTAKE_STEPS;
  /** Why the last photo could not be prepared, shown until the next one. */
  protected readonly problem = signal<Exclude<AddPhotoOutcome, 'saved' | 'signed-out'> | null>(null);
  protected readonly problemKey = computed(() => {
    switch (this.problem()) {
      case 'too-large':
        return 'photos.tooLarge';
      case 'unsupported':
        return 'photos.unsupported';
      case 'unreadable':
        return 'photos.unreadable';
      default:
        return null;
    }
  });
  /**
   * The open photo by ID, read from the store: when its links are renewed, the viewer gets the new ones
   * instead of keeping expired links.
   */
  private readonly viewingId = signal<string | null>(null);
  protected readonly viewing = computed(() => this.store.photos().find((p) => p.id === this.viewingId()) ?? null);

  protected readonly kindOptions = computed<readonly IbSegmentedOption<PhotoKind>[]>(() => {
    this.localization.currentLanguage();
    return KINDS.map((value) => ({ value, label: this.transloco.translate(`photos.kind.${value}`) }));
  });

  protected readonly currentStep = computed(() => (this.guided() ? (this.steps[this.step()] ?? null) : null));

  protected readonly localItems = computed(() =>
    this.outbox.forJob(this.jobId()).filter((item): item is PhotoOutboxItem => item.kind === 'photo'),
  );
  protected readonly waiting = computed(
    () => this.preparing().length + this.localItems().filter((i) => i.state === 'waiting').length,
  );
  protected readonly failed = computed(() => this.localItems().filter((i) => i.state === 'failed').length);
  private readonly preparing = computed(() => this.outbox.preparing().filter((p) => p.jobId === this.jobId()));

  protected readonly tiles = computed<readonly Tile[]>(() => {
    const sending = this.outbox.sending();
    const saved = new Set(this.store.photos().map((p) => p.id));
    return [
      ...this.preparing().map((p): Tile => ({ type: 'preparing', id: p.id })),
      ...this.localItems()
        .filter((item) => !saved.has(item.id))
        .map((item): Tile => ({ type: 'local', item, uploading: sending.has(item.id) })),
      ...[...this.store.photos()].reverse().map((photo): Tile => ({ type: 'saved', photo })),
    ];
  });

  constructor() {
    this.processor.warm();
    this.processor.startLocation();
    inject(DestroyRef).onDestroy(() => this.processor.stopLocation());
    effect(() => this.store.load(this.jobId()));
  }

  protected tileKey(tile: Tile): string {
    return tile.type === 'preparing' ? tile.id : tile.type === 'local' ? tile.item.id : tile.photo.id;
  }

  /** Every file the camera or gallery returns starts its own pipeline at once. */
  protected view(photo: JobPhotoDto | null): void {
    this.viewingId.set(photo?.id ?? null);
  }

  protected async onFiles(event: Event, source: PhotoSource): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const files = Array.from(inputEl.files ?? []);
    inputEl.value = '';
    if (files.length === 0) {
      return;
    }
    const kind = this.currentStep()?.kind ?? this.kind();
    if (this.currentStep()) {
      this.next();
    }
    this.problem.set(null);
    const capturedAt = new Date();
    const results = await Promise.all(
      files.map((file) => this.outbox.addPhoto(this.jobId(), kind, file, capturedAt, source)),
    );
    const failed = results.find(
      (r): r is Exclude<AddPhotoOutcome, 'saved' | 'signed-out'> => r !== 'saved' && r !== 'signed-out',
    );
    if (failed) {
      this.problem.set(failed);
    }
  }

  protected next(): void {
    this.step.update((s) => s + 1);
  }

  protected finishGuide(): void {
    this.guidedDone.emit();
  }

  protected failureText(item: PhotoOutboxItem): string {
    const key = `errors.codes.${(item.failure ?? '').replaceAll('.', '_')}`;
    const text = this.transloco.translate(key);
    return text && text !== key ? text : this.transloco.translate('errors.generic');
  }

  protected async remove(photo: JobPhotoDto): Promise<void> {
    const ok = await this.confirm.confirm({
      title: this.transloco.translate('photos.confirmRemoveTitle'),
      message: this.transloco.translate('photos.confirmRemoveMessage'),
      confirmLabel: this.transloco.translate('photos.confirmRemove'),
      cancelLabel: this.transloco.translate('photos.keep'),
      tone: 'danger',
    });
    if (ok && (await this.store.remove(photo.id))) {
      this.viewingId.set(null);
      this.toast.show('success', this.transloco.translate('photos.removed'));
    }
  }
}

import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { IbButtonDirective, IbCardComponent, IbConfirmService, IbErrorBannerComponent, IbToastService } from '@sankrav.garage/ui';
import { firstValueFrom } from 'rxjs';
import type { FavouriteDto, JobLineKind } from '../../core/api/work.contracts';
import { extractProblemMessage } from '../../core/api/problem-error';
import { formatRupees, parseRupees, rupeesInput } from '../../core/money/money';
import { AuthService } from '../../core/auth/auth.service';
import { WorkService } from '../../core/work/work.service';
import { REASON_MAX, REASON_MIN } from '../jobs/detail/job-line-form.component';

const MIN_LINK_DAYS = 1;
/** The same bounds as ApprovalRequest.MinLinkDays/MaxLinkDays on the server. */
const MAX_LINK_DAYS = 14;
const DEFAULT_LINK_DAYS = 7;

/** Empty, or 10 to 500 characters: the same rule as a job line's why-needed and impact (Line.InvalidReason). */
export function favouriteReasonValid(text: string): boolean {
  const length = text.trim().length;
  return length === 0 || (length >= REASON_MIN && length <= REASON_MAX);
}

interface FavouriteDraft {
  id: string | null;
  kind: JobLineKind;
  description: string;
  reasonNeeded: string;
  impactIfNotDone: string;
  unit: string;
  price: string;
}

const EMPTY_DRAFT: FavouriteDraft = {
  id: null,
  kind: 'Part',
  description: '',
  reasonNeeded: '',
  impactIfNotDone: '',
  unit: 'pc',
  price: '',
};

/**
 * Owner settings for Stage 5: how long approval links last, whether mechanics see prices, and the list of
 * favourite parts and labour that staff pick when adding a line.
 */
@Component({
  selector: 'app-work-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, TranslocoPipe, IbButtonDirective, IbCardComponent, IbErrorBannerComponent],
  templateUrl: './work-settings.component.html',
})
export class WorkSettingsComponent {
  private readonly api = inject(WorkService);
  private readonly transloco = inject(TranslocoService);
  private readonly toast = inject(IbToastService);
  private readonly confirmService = inject(IbConfirmService);
  private readonly auth = inject(AuthService);
  /** Bumped on every workshop change, so a late answer for the old workshop is dropped. */
  private generation = 0;

  protected readonly minDays = MIN_LINK_DAYS;
  protected readonly maxDays = MAX_LINK_DAYS;
  protected readonly formatRupees = formatRupees;
  protected readonly loaded = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly linkDays = signal(DEFAULT_LINK_DAYS);
  protected readonly hidePrices = signal(false);
  protected readonly favourites = signal<readonly FavouriteDto[]>([]);
  protected readonly draft = signal<FavouriteDraft | null>(null);
  protected readonly reasonMin = REASON_MIN;
  protected readonly reasonMax = REASON_MAX;
  protected readonly reasonValid = favouriteReasonValid;

  constructor() {
    // Loads now, and again from scratch whenever the person switches workshop.
    effect(() => {
      const workshopId = this.auth.activeWorkshopId();
      untracked(() => {
        this.generation++;
        this.loaded.set(false);
        this.saving.set(false);
        this.draft.set(null);
        this.favourites.set([]);
        this.linkDays.set(DEFAULT_LINK_DAYS);
        this.hidePrices.set(false);
        this.error.set(null);
        if (workshopId) {
          void this.load();
        }
      });
    });
  }

  protected linkDaysValid(): boolean {
    const days = this.linkDays();
    return Number.isInteger(days) && days >= MIN_LINK_DAYS && days <= MAX_LINK_DAYS;
  }

  protected async saveSettings(): Promise<void> {
    if (!this.linkDaysValid()) {
      return;
    }
    await this.run(async (stale) => {
      const saved = await firstValueFrom(
        this.api.updateSettings({ approvalLinkDays: this.linkDays(), hidePricesFromMechanics: this.hidePrices() }),
      );
      if (stale()) {
        return;
      }
      this.linkDays.set(saved.approvalLinkDays);
      this.hidePrices.set(saved.hidePricesFromMechanics);
      this.toast.show('success', this.transloco.translate('work.settingsSaved'));
    });
  }

  protected newFavourite(): void {
    this.draft.set({ ...EMPTY_DRAFT });
  }

  protected editFavourite(favourite: FavouriteDto): void {
    this.draft.set({
      id: favourite.id,
      kind: favourite.kind,
      description: favourite.description,
      reasonNeeded: favourite.reasonNeeded ?? '',
      impactIfNotDone: favourite.impactIfNotDone ?? '',
      unit: favourite.unit,
      price: rupeesInput(favourite.unitPricePaise),
    });
  }

  protected patchDraft(change: Partial<FavouriteDraft>): void {
    this.draft.update((current) => (current ? { ...current, ...change } : current));
  }

  protected draftValid(draft: FavouriteDraft): boolean {
    return (
      draft.description.trim() !== '' &&
      draft.unit.trim() !== '' &&
      parseRupees(draft.price) !== null &&
      favouriteReasonValid(draft.reasonNeeded) &&
      favouriteReasonValid(draft.impactIfNotDone)
    );
  }

  protected async saveFavourite(draft: FavouriteDraft): Promise<void> {
    const price = parseRupees(draft.price);
    if (!this.draftValid(draft) || price === null) {
      return;
    }
    const body = {
      kind: draft.kind,
      description: draft.description.trim(),
      reasonNeeded: draft.reasonNeeded.trim() || null,
      impactIfNotDone: draft.impactIfNotDone.trim() || null,
      unit: draft.unit.trim(),
      unitPricePaise: Number(price),
    };
    await this.run(async (stale) => {
      await firstValueFrom(this.api.saveFavourite(body, draft.id ?? undefined));
      if (stale()) {
        return;
      }
      this.draft.set(null);
      const favourites = await firstValueFrom(this.api.listFavourites());
      if (stale()) {
        return;
      }
      this.favourites.set(favourites);
      this.toast.show('success', this.transloco.translate('work.favouriteSaved'));
    });
  }

  protected async removeFavourite(favourite: FavouriteDto): Promise<void> {
    const t = (key: string): string => this.transloco.translate(key);
    const generation = this.generation;
    const confirmed = await this.confirmService.confirm({
      title: favourite.description,
      message: t('work.removeFavouriteConfirm'),
      confirmLabel: t('work.removeFavourite'),
      cancelLabel: t('work.cancel'),
      tone: 'danger',
    });
    // A favourite of the workshop that was active when the question was asked is never removed from another one.
    if (confirmed && generation === this.generation) {
      await this.run(async (stale) => {
        await firstValueFrom(this.api.removeFavourite(favourite.id));
        if (stale()) {
          return;
        }
        const favourites = await firstValueFrom(this.api.listFavourites());
        if (!stale()) {
          this.favourites.set(favourites);
        }
      });
    }
  }

  private async load(): Promise<void> {
    await this.run(async (stale) => {
      const [settings, favourites] = await Promise.all([
        firstValueFrom(this.api.getSettings()),
        firstValueFrom(this.api.listFavourites()),
      ]);
      if (stale()) {
        return;
      }
      this.linkDays.set(settings.approvalLinkDays);
      this.hidePrices.set(settings.hidePricesFromMechanics);
      this.favourites.set(favourites);
      this.loaded.set(true);
    });
  }

  /**
   * Runs one call. Its answer, error and busy flag belong to the workshop that was active when it started: once the
   * person switches workshop, `stale()` turns true and nothing it brings back touches the screen.
   */
  private async run(work: (stale: () => boolean) => Promise<void>): Promise<void> {
    const generation = this.generation;
    const stale = (): boolean => generation !== this.generation;
    this.saving.set(true);
    this.error.set(null);
    try {
      await work(stale);
    } catch (err: unknown) {
      if (!stale()) {
        this.error.set(extractProblemMessage(err, this.transloco));
      }
    } finally {
      if (!stale()) {
        this.saving.set(false);
      }
    }
  }
}

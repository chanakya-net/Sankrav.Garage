import { computed, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { tapResponse } from '@ngrx/operators';
import { patchState, signalStore, type, withComputed, withHooks, withMethods, withProps, withState } from '@ngrx/signals';
import { entityConfig, removeAllEntities, setAllEntities, withEntities } from '@ngrx/signals/entities';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { IbToastService } from '@sankrav.garage/ui';
import { EMPTY, type Observable, concatMap, exhaustMap, firstValueFrom, forkJoin, pipe, switchMap, tap } from 'rxjs';
import type { WorkshopDocumentSettingsDto } from '../../core/api/documents.contracts';
import type { StaffInvitationDto, WorkshopDto, WorkshopMemberDto, WorkshopRole } from '../../core/api/garage.contracts';
import { extractProblemMessage } from '../../core/api/problem-error';
import { AuthService } from '../../core/auth/auth.service';
import { DocumentService } from '../../core/documents/document.service';
import { WorkshopService } from '../../core/workshops/workshop.service';
import {
  clearRequestStatus,
  setError,
  setFulfilled,
  setPending,
  withRequestStatus,
} from '../../shared/state/request-status.feature';

interface StaffState {
  readonly loading: boolean;
  /** The workshop profile; the ageing setting is part of it. */
  readonly workshop: WorkshopDto | null;
  readonly ageingSaving: boolean;
  readonly ageingError: string | null;
  readonly documentSettings: WorkshopDocumentSettingsDto | null;
  readonly docSettingsSaving: boolean;
  readonly docSettingsError: string | null;
}

const initialState: StaffState = {
  loading: false,
  workshop: null,
  ageingSaving: false,
  ageingError: null,
  documentSettings: null,
  docSettingsSaving: false,
  docSettingsError: null,
};

const memberConfig = entityConfig({
  entity: type<WorkshopMemberDto>(),
  collection: 'member',
  selectId: (member) => member.memberId,
});
const invitationConfig = entityConfig({ entity: type<StaffInvitationDto>(), collection: 'invitation' });

/** Staff and workshop settings for the active workshop. Provided by the staff screen. */
export const StaffStore = signalStore(
  withState(initialState),
  withEntities(memberConfig),
  withEntities(invitationConfig),
  withRequestStatus(),
  withProps(() => ({
    _workshops: inject(WorkshopService),
    _documents: inject(DocumentService),
    _auth: inject(AuthService),
    _transloco: inject(TranslocoService),
    _toast: inject(IbToastService),
  })),
  withComputed(({ memberEntities, _auth }) => ({
    members: memberEntities,
    activeCount: computed(() => memberEntities().filter((m) => m.status === 'Active').length),
    selfMemberId: computed(() => _auth.activeWorkshop()?.memberId ?? null),
  })),
  withMethods((store) => {
    /** switchMap: switching workshop drops replies still on their way for the previous one. */
    const load = rxMethod<string | null>(
      pipe(
        tap(() =>
          patchState(store, removeAllEntities(memberConfig), removeAllEntities(invitationConfig), clearRequestStatus()),
        ),
        switchMap((workshopId) => {
          if (!workshopId) {
            patchState(store, { ...initialState });
            return EMPTY;
          }
          patchState(store, { loading: true });
          return forkJoin({
            staff: fetchStaff(store._workshops, workshopId),
            workshop: store._workshops.getWorkshop(workshopId),
            documentSettings: store._documents.getSettings(),
          }).pipe(
            tapResponse({
              next: ({ staff, workshop, documentSettings }) =>
                patchState(store, ...staffUpdaters(staff), { workshop, documentSettings, loading: false }),
              error: (err: unknown) =>
                patchState(store, { loading: false }, setError(extractProblemMessage(err, store._transloco))),
            }),
          );
        }),
      ),
    );
    /** After a change, only the two lists are fetched again; switchMap keeps the newest. */
    const refreshStaff = rxMethod<void>(
      switchMap(() => {
        const workshopId = store._auth.activeWorkshopId();
        return workshopId
          ? fetchStaff(store._workshops, workshopId).pipe(
              tapResponse({
                next: (staff) => patchState(store, ...staffUpdaters(staff)),
                error: (err: unknown) => patchState(store, setError(extractProblemMessage(err, store._transloco))),
              }),
            )
          : EMPTY;
      }),
    );
    return {
      load,
      refreshStaff,
      reload(): void {
        load(store._auth.activeWorkshopId());
      },
    };
  }),
  withMethods((store) => {
    /** Runs one staff change, then reloads both lists so they show what the server now holds. */
    const runChange = (work: (workshopId: string) => Observable<unknown>): Observable<unknown> => {
      const workshopId = store._auth.activeWorkshopId();
      if (!workshopId) {
        return EMPTY;
      }
      patchState(store, setPending());
      return work(workshopId).pipe(
        tapResponse({
          next: () => {
            patchState(store, setFulfilled());
            store.refreshStaff();
          },
          error: (err: unknown) => patchState(store, setError(extractProblemMessage(err, store._transloco))),
        }),
      );
    };

    return {
      /** Resolves true once the invitation is sent, so the screen can clear the form. */
      async invite(email: string, role: WorkshopRole): Promise<boolean> {
        const workshopId = store._auth.activeWorkshopId();
        if (!workshopId || store.busy()) {
          return false;
        }
        patchState(store, setPending());
        try {
          await firstValueFrom(store._workshops.inviteStaff(workshopId, email.trim(), role));
          patchState(store, setFulfilled());
          store._toast.show('success', store._transloco.translate('staff.inviteSent'));
          store.refreshStaff();
          return true;
        } catch (err: unknown) {
          patchState(store, setError(extractProblemMessage(err, store._transloco)));
          return false;
        }
      },
      /** concatMap: role changes go to the server one after another, in the order they were made. */
      changeRole: rxMethod<{ readonly memberId: string; readonly role: WorkshopRole }>(
        concatMap(({ memberId, role }) =>
          runChange((workshopId) => store._workshops.changeMemberRole(workshopId, memberId, role)),
        ),
      ),
      withdraw: rxMethod<string>(
        concatMap((id) => runChange((workshopId) => store._workshops.withdraw(workshopId, id))),
      ),
      removeMember: rxMethod<string>(
        concatMap((memberId) => runChange((workshopId) => store._workshops.removeMember(workshopId, memberId))),
      ),
    };
  }),
  withMethods((store) => ({
    /** exhaustMap: a second tap on Save while one is on its way is ignored. */
    saveAgeing: rxMethod<number>(
      exhaustMap((jobAgeingDays) => {
        const workshop = store.workshop();
        if (!workshop) {
          return EMPTY;
        }
        patchState(store, { ageingSaving: true, ageingError: null });
        return store._workshops.updateWorkshop(workshop, { jobAgeingDays }).pipe(
          tapResponse({
            next: (saved) => {
              patchState(store, { workshop: saved, ageingSaving: false });
              store._toast.show('success', store._transloco.translate('staff.ageingSaved'));
            },
            error: (err: unknown) =>
              patchState(store, { ageingSaving: false, ageingError: extractProblemMessage(err, store._transloco) }),
          }),
        );
      }),
    ),
    saveDocumentSettings: rxMethod<WorkshopDocumentSettingsDto>(
      exhaustMap((settings) => {
        patchState(store, { docSettingsSaving: true, docSettingsError: null });
        return store._documents.updateSettings(settings).pipe(
          tapResponse({
            next: (saved) => {
              patchState(store, { documentSettings: saved, docSettingsSaving: false });
              store._toast.show('success', store._transloco.translate('staff.docSettingsSaved'));
            },
            error: (err: unknown) =>
              patchState(store, {
                docSettingsSaving: false,
                docSettingsError: extractProblemMessage(err, store._transloco),
              }),
          }),
        );
      }),
    ),
  })),
  withHooks({
    onInit(store) {
      store.load(store._auth.activeWorkshopId);
    },
  }),
);

interface StaffLists {
  readonly members: readonly WorkshopMemberDto[];
  readonly invitations: readonly StaffInvitationDto[];
}

function fetchStaff(workshops: WorkshopService, workshopId: string): Observable<StaffLists> {
  return forkJoin({
    members: workshops.listMembers(workshopId),
    invitations: workshops.listInvitations(workshopId),
  });
}

/** Only invitations still waiting for an answer are listed. */
function staffUpdaters({ members, invitations }: StaffLists) {
  return [
    setAllEntities([...members], memberConfig),
    setAllEntities(
      invitations.filter((inv) => !inv.acceptedAt && !inv.revokedAt),
      invitationConfig,
    ),
  ] as const;
}

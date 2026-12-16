import type {
  JobAssigneeDto,
  JobDelayReason,
  JobDetailDto,
  JobWorkStatus,
} from '../../../core/api/jobs.contracts';
import type { IntakeFormValue } from '../../../core/jobs/intake-draft.storage';
import { intakeFromForm } from '../../../core/jobs/job-presentation';

/** A change that must name the revision the person was looking at. */
export type JobChange =
  | { readonly kind: 'intake'; readonly form: IntakeFormValue }
  /** A status move leaves the delay reason out so it keeps whatever is current on the server. */
  | { readonly kind: 'status'; readonly status: JobWorkStatus; readonly delayReason?: JobDelayReason }
  /** Only the delay reason. Sent with the job's status as the server last reported it, so a retry never moves the job back. */
  | { readonly kind: 'delay'; readonly delayReason: JobDelayReason }
  | { readonly kind: 'assignment'; readonly memberId: string | null };

export interface JobConflict {
  readonly change: JobChange;
  /** The person's edit laid over the version they were looking at. */
  readonly mine: JobDetailDto;
  /** The server's current job from the 409 reply. */
  readonly theirs: JobDetailDto;
}

export function applyChangeLocally(
  job: JobDetailDto,
  change: JobChange,
  assignees: readonly JobAssigneeDto[],
): JobDetailDto {
  switch (change.kind) {
    case 'intake': {
      const { intake, expectedHandover } = intakeFromForm(change.form);
      return { ...job, intake, expectedHandover };
    }
    case 'status':
      return { ...job, workStatus: change.status, delayReason: change.delayReason ?? job.delayReason };
    case 'delay':
      return { ...job, delayReason: change.delayReason };
    case 'assignment':
      return {
        ...job,
        assignee: change.memberId ? (assignees.find((a) => a.memberId === change.memberId) ?? job.assignee) : null,
      };
  }
}

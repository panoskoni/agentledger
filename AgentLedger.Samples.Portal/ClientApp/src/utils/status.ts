import type { RunStatus, StepStatus } from '../api/types';

/** The colour family of a status chip or timeline dot. */
export type StatusTone = 'default' | 'info' | 'success' | 'warning' | 'error';

interface StatusLook {
  label: string;
  tone: StatusTone;
}

const runStatuses = {
  Running: { label: 'Running', tone: 'info' },
  Waiting: { label: 'Waiting for approval', tone: 'warning' },
  Completed: { label: 'Completed', tone: 'success' },
  Failed: { label: 'Failed', tone: 'error' },
  OutcomeUnknown: { label: 'Outcome unknown', tone: 'error' },
  Expired: { label: 'Expired', tone: 'default' },
} satisfies Record<RunStatus, StatusLook>;

const stepStatuses = {
  Started: { label: 'In progress', tone: 'info' },
  Waiting: { label: 'Waiting', tone: 'warning' },
  Completed: { label: 'Done', tone: 'success' },
  Failed: { label: 'Failed', tone: 'error' },
  OutcomeUnknown: { label: 'Outcome unknown', tone: 'error' },
  Expired: { label: 'Expired', tone: 'default' },
} satisfies Record<StepStatus, StatusLook>;

/** The label and colour of a run status. */
export function runStatusLook(status: string): StatusLook {
  return lookUp(runStatuses, status);
}

/** The label and colour of a step status. */
export function stepStatusLook(status: string): StatusLook {
  return lookUp(stepStatuses, status);
}

/** A run that goes on by itself or after an approval, so the details page follows it closely. */
export function isActive(status: RunStatus): boolean {
  return status === 'Running' || status === 'Waiting';
}

// An unknown status from a newer agent still renders, as itself.
function lookUp(looks: Partial<Record<string, StatusLook>>, status: string): StatusLook {
  return looks[status] ?? { label: status, tone: 'default' };
}

/** The status of a refund run, as the refund agent names it. */
export type RunStatus =
  'Running' | 'Completed' | 'Failed' | 'OutcomeUnknown' | 'Waiting' | 'Expired';

/** The status of one step of a run. */
export type StepStatus =
  'Started' | 'Completed' | 'Failed' | 'OutcomeUnknown' | 'Waiting' | 'Expired';

/** A claim of the signed-in user, as `/bff/user` returns it. */
export interface Claim {
  type: string;
  value: unknown;
}

/** The signed-in user, read from the claims of the BFF session. */
export interface Session {
  subject: string;
  name: string;
  email: string | null;
  logoutUrl: string;
}

/** Who the refund agent sees behind the token, and whether that caller may approve refunds. */
export interface Caller {
  callerId: string;
  name: string;
  canApprove: boolean;
}

/** Counts of the latest refunds; public, without personal data. */
export interface RefundSummary {
  total: number;
  running: number;
  waiting: number;
  completed: number;
  failed: number;
  outcomeUnknown: number;
  expired: number;
  sampleSize: number;
}

/** A refund of the signed-in user, as the list shows it. */
export interface RefundListItem {
  runId: string;
  text: string;
  status: RunStatus;
  requestedBy: string;
  createdAt: string;
  updatedAt: string;
}

/** How a refund ended. */
export interface RefundResult {
  outcome: 'Refunded' | 'NotRefunded';
  orderId: string;
  amount: number;
  chargeId?: string | null;
  explanation: string;
}

/** One step of a refund run. */
export interface RefundStep {
  sequence: number;
  name: string;
  status: StepStatus;
  request?: string | null;
  waitUntil?: string | null;
  startedAt: string;
  completedAt?: string | null;
}

/** A refund run with its steps. */
export interface RefundRun {
  runId: string;
  status: RunStatus;
  text: string;
  requestedBy: string;
  createdAt: string;
  updatedAt: string;
  result?: RefundResult | null;
  error?: string | null;
  waitUntil?: string | null;
  steps: RefundStep[];
}

/** A refund that waits for an approver. */
export interface ApprovalItem {
  runId: string;
  text: string;
  requestedBy: string;
  createdAt: string;
  request: string;
  waitUntil: string;
}

/** The answer to a new refund request. */
export interface RefundAccepted {
  runId: string;
}

/** The decision of an approver. */
export interface ApprovalDecision {
  approved: boolean;
  comment?: string;
}

/** The `{ items }` envelope of the list endpoints. */
export interface ItemsResponse<T> {
  items: T[];
}

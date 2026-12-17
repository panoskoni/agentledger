import type {
  ApprovalItem,
  Caller,
  Claim,
  RefundListItem,
  RefundRun,
  RefundSummary,
  SettlementItem,
} from '../api/types';

export const aliceClaims: Claim[] = [
  { type: 'sub', value: '1' },
  { type: 'name', value: 'Alice Smith' },
  { type: 'email', value: 'AliceSmith@example.com' },
  { type: 'bff:logout_url', value: '/bff/logout?sid=session-1' },
];

export const bobClaims: Claim[] = [
  { type: 'sub', value: '2' },
  { type: 'name', value: 'Bob Smith' },
  { type: 'email', value: 'BobSmith@example.com' },
  { type: 'bff:logout_url', value: '/bff/logout?sid=session-2' },
];

export const alice: Caller = { callerId: '1', name: 'Alice Smith', canApprove: false };
export const bob: Caller = { callerId: '2', name: 'Bob Smith', canApprove: true };

export const summary: RefundSummary = {
  total: 12,
  running: 1,
  waiting: 2,
  completed: 7,
  failed: 1,
  outcomeUnknown: 0,
  expired: 1,
  sampleSize: 12,
};

export const completedRefund: RefundListItem = {
  runId: '0193a1b2-0000-7000-8000-000000000001',
  text: 'Please refund 40 EUR for order-1001, the parcel arrived damaged.',
  status: 'Completed',
  requestedBy: 'Alice Smith',
  createdAt: '2026-12-03T09:00:00Z',
  updatedAt: '2026-12-03T09:00:05Z',
};

export const waitingRefund: RefundListItem = {
  runId: '0193a1b2-0000-7000-8000-000000000003',
  text: 'Please refund 450 EUR for order-1003, the jacket does not fit.',
  status: 'Waiting',
  requestedBy: 'Alice Smith',
  createdAt: '2026-12-03T10:00:00Z',
  updatedAt: '2026-12-03T10:00:02Z',
};

export function runningRun(runId: string): RefundRun {
  return {
    runId,
    status: 'Running',
    text: completedRefund.text,
    requestedBy: 'Alice Smith',
    createdAt: '2026-12-03T09:00:00Z',
    updatedAt: '2026-12-03T09:00:01Z',
    result: null,
    error: null,
    waitUntil: null,
    steps: [
      {
        sequence: 1,
        name: 'read-request',
        status: 'Completed',
        request: null,
        waitUntil: null,
        startedAt: '2026-12-03T09:00:00Z',
        completedAt: '2026-12-03T09:00:01Z',
      },
    ],
  };
}

export function completedRun(runId: string): RefundRun {
  return {
    ...runningRun(runId),
    status: 'Completed',
    updatedAt: '2026-12-03T09:00:05Z',
    result: {
      outcome: 'Refunded',
      orderId: 'order-1001',
      amount: 40,
      chargeId: 'ch_1',
      explanation: 'Below the approval threshold.',
    },
    steps: [
      ...runningRun(runId).steps,
      {
        sequence: 2,
        name: 'pay-refund',
        status: 'Completed',
        request: null,
        waitUntil: null,
        startedAt: '2026-12-03T09:00:02Z',
        completedAt: '2026-12-03T09:00:04Z',
      },
    ],
  };
}

export const approval: ApprovalItem = {
  runId: waitingRefund.runId,
  text: waitingRefund.text,
  requestedBy: 'Alice Smith',
  createdAt: waitingRefund.createdAt,
  request: 'Refund 450 EUR for order-1003.',
  waitUntil: '2026-12-04T10:00:00Z',
};

const unknownRunId = '0193a1b2-0000-7000-8000-000000000004';

export const unknownPayment: SettlementItem = {
  runId: unknownRunId,
  text: 'Please refund 80 EUR for order-1004, the lamp never arrived.',
  requestedBy: 'Alice Smith',
  createdAt: '2026-12-03T11:00:00Z',
  approvedRequest: null,
  idempotencyKey: `${unknownRunId}:pay-refund`,
  unknownSince: '2026-12-03T11:00:10Z',
};

export function unknownRun(runId: string): RefundRun {
  return {
    ...runningRun(runId),
    status: 'OutcomeUnknown',
    error: 'AgentLedger.Common.Exceptions.ToolOutcomeUnknownException',
  };
}

import { useMutation, useQuery, useQueryClient, type Query } from '@tanstack/react-query';

import {
  createRefund,
  decideApproval,
  getCaller,
  getRefund,
  getSummary,
  listApprovals,
  listRefunds,
  listSettlements,
  settlePayment,
} from '../api/refunds';
import type { ApprovalDecision, PaymentSettlement, RefundRun } from '../api/types';
import { isActive } from '../utils/status';
import { confirmSession } from './session';

/** How often the details page asks again while a run is still moving. */
export const pollIntervalMs = 2000;

/**
 * How often it asks while the outcome of the payment is unknown. Such a refund has no deadline and
 * waits for a person who looks the charge up, so a page left open asks rarely.
 */
export const unknownOutcomePollIntervalMs = 30_000;

const queryKeys = {
  caller: ['caller'] as const,
  summary: ['summary'] as const,
  refunds: ['refunds'] as const,
  refund: (runId: string) => ['refunds', runId] as const,
  approvals: ['approvals'] as const,
  settlements: ['settlements'] as const,
};

/**
 * Polls a run while it runs or waits, and slowly while its payment is unknown; a finished run does
 * not change any more. A failed poll
 * stops the polling, since the data of the last success would keep it going for ever; a refetch
 * that succeeds again starts it anew.
 */
function refetchWhileActive(query: Query<RefundRun>): number | false {
  if (query.state.status === 'error') {
    return false;
  }

  const run = query.state.data;
  if (run?.status === 'OutcomeUnknown') {
    return unknownOutcomePollIntervalMs;
  }

  return run && isActive(run.status) ? pollIntervalMs : false;
}

/** The caller as the refund agent sees it, read only once someone is signed in. */
export function useCaller(enabled: boolean) {
  return useQuery({ queryKey: queryKeys.caller, queryFn: getCaller, enabled, staleTime: 60_000 });
}

/** The public counts of the landing page. */
export function useSummary() {
  return useQuery({
    queryKey: queryKeys.summary,
    queryFn: getSummary,
    // It needs no session, so a 401 of the agent says nothing about the one of the user.
    meta: { anonymous: true },
  });
}

/** The refunds of the signed-in user. */
export function useRefunds() {
  return useQuery({ queryKey: queryKeys.refunds, queryFn: () => listRefunds() });
}

/** One refund run, polled while it can still change. */
export function useRefund(runId: string) {
  return useQuery({
    queryKey: queryKeys.refund(runId),
    queryFn: () => getRefund(runId),
    refetchInterval: refetchWhileActive,
  });
}

/** The refunds that wait for an approver; only approvers may read them. */
export function useApprovals(enabled: boolean) {
  return useQuery({ queryKey: queryKeys.approvals, queryFn: () => listApprovals(), enabled });
}

/** The refunds whose payment is unknown; only approvers may read them. */
export function useSettlements(enabled: boolean) {
  return useQuery({ queryKey: queryKeys.settlements, queryFn: () => listSettlements(), enabled });
}

/** Files a refund request and refreshes the list. */
export function useCreateRefund() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (text: string) => {
      await confirmSession(queryClient);
      return createRefund(text);
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.refunds }),
  });
}

/** Approves or rejects a waiting refund and refreshes the lists it changes. */
export function useDecideApproval() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ runId, decision }: { runId: string; decision: ApprovalDecision }) => {
      await confirmSession(queryClient);
      return decideApproval(runId, decision);
    },
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.approvals }),
        queryClient.invalidateQueries({ queryKey: queryKeys.refunds }),
      ]),
  });
}

/** Settles an unknown payment and refreshes what it changes. */
export function useSettlePayment() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ runId, settlement }: { runId: string; settlement: PaymentSettlement }) => {
      await confirmSession(queryClient);
      return settlePayment(runId, settlement);
    },
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.settlements }),
        queryClient.invalidateQueries({ queryKey: queryKeys.refunds }),
        queryClient.invalidateQueries({ queryKey: queryKeys.summary }),
      ]),
  });
}

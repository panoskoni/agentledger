import { useMutation, useQuery, useQueryClient, type Query } from '@tanstack/react-query';

import {
  createRefund,
  decideApproval,
  getCaller,
  getRefund,
  getSummary,
  listApprovals,
  listRefunds,
} from '../api/refunds';
import { getSession } from '../api/session';
import type { ApprovalDecision, RefundRun } from '../api/types';
import { isActive } from '../utils/status';

/** How often the details page asks again while a run is still moving. */
export const pollIntervalMs = 2000;

const queryKeys = {
  session: ['session'] as const,
  caller: ['caller'] as const,
  summary: ['summary'] as const,
  refunds: ['refunds'] as const,
  refund: (runId: string) => ['refunds', runId] as const,
  approvals: ['approvals'] as const,
};

/**
 * Polls a run while it runs or waits; a finished run does not change any more. A failed poll
 * stops the polling, since the data of the last success would keep it going for ever; a refetch
 * that succeeds again starts it anew.
 */
function refetchWhileActive(query: Query<RefundRun>): number | false {
  if (query.state.status === 'error') {
    return false;
  }

  const run = query.state.data;
  return run && isActive(run.status) ? pollIntervalMs : false;
}

/** The BFF session; `null` when nobody is signed in. */
export function useSession() {
  return useQuery({ queryKey: queryKeys.session, queryFn: getSession, staleTime: 60_000 });
}

/** The caller as the refund agent sees it, read only once someone is signed in. */
export function useCaller(enabled: boolean) {
  return useQuery({ queryKey: queryKeys.caller, queryFn: getCaller, enabled, staleTime: 60_000 });
}

/** The public counts of the landing page. */
export function useSummary() {
  return useQuery({ queryKey: queryKeys.summary, queryFn: getSummary });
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

/** Files a refund request and refreshes the list. */
export function useCreateRefund() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: createRefund,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.refunds }),
  });
}

/** Approves or rejects a waiting refund and refreshes the lists it changes. */
export function useDecideApproval() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ runId, decision }: { runId: string; decision: ApprovalDecision }) =>
      decideApproval(runId, decision),
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.approvals }),
        queryClient.invalidateQueries({ queryKey: queryKeys.refunds }),
      ]),
  });
}

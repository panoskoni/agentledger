import { requestJson, signIn, UnauthorizedError } from './bffClient';
import type {
  ApprovalDecision,
  ApprovalItem,
  Caller,
  ItemsResponse,
  RefundAccepted,
  RefundListItem,
  RefundRun,
  RefundSummary,
} from './types';

/**
 * Calls the refund endpoints that need the user's token. A 401 means the session ended, so the
 * user goes to the sign-in and comes back to the same page.
 */
async function requestRefunds<T>(path: string, init?: RequestInit): Promise<T> {
  try {
    return await requestJson<T>(`/api/refunds${path}`, init);
  } catch (error) {
    if (error instanceof UnauthorizedError) {
      signIn();
    }

    throw error;
  }
}

/** Who the refund agent sees behind the session, and whether that caller may approve. */
export function getCaller(): Promise<Caller> {
  return requestRefunds<Caller>('/me');
}

/** The newest refunds of the signed-in user. */
export async function listRefunds(limit = 20): Promise<RefundListItem[]> {
  const response = await requestRefunds<ItemsResponse<RefundListItem>>(`?limit=${limit}`);
  return response.items;
}

/** One refund run with its steps; the agent answers 404 for a run of someone else. */
export function getRefund(runId: string): Promise<RefundRun> {
  return requestRefunds<RefundRun>(`/${encodeURIComponent(runId)}`);
}

/** Files a refund request; the agent works on it in the background. */
export function createRefund(text: string): Promise<RefundAccepted> {
  return requestRefunds<RefundAccepted>('', { method: 'POST', body: JSON.stringify({ text }) });
}

/** The refunds that wait for an approver. */
export async function listApprovals(limit = 50): Promise<ApprovalItem[]> {
  const response = await requestRefunds<ItemsResponse<ApprovalItem>>(`/approvals?limit=${limit}`);
  return response.items;
}

/** Approves or rejects a waiting refund. */
export function decideApproval(runId: string, decision: ApprovalDecision): Promise<unknown> {
  return requestRefunds(`/${encodeURIComponent(runId)}/approval`, {
    method: 'POST',
    body: JSON.stringify(decision),
  });
}

/** The public counts; the BFF calls the agent with its own client token, so no sign-in is needed. */
export function getSummary(): Promise<RefundSummary> {
  return requestJson<RefundSummary>('/api/summary');
}

import { requestJson, signIn, UnauthorizedError } from './bffClient';
import type {
  ApprovalDecision,
  ApprovalItem,
  ApprovalList,
  Caller,
  NewRefund,
  RefundAccepted,
  RefundList,
  RefundListItem,
  RefundRun,
  RefundSummary,
} from './types';

/**
 * Calls the refund endpoints that need the user's token. A 401 on a read means the session ended,
 * so the user goes to the sign-in and comes back to the same page.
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

/**
 * Sends a change to the refund endpoints. A 401 is thrown without leaving the page, so the form
 * keeps what the user typed and the error offers the sign-in instead.
 */
function sendRefunds<T>(path: string, body: unknown): Promise<T> {
  return requestJson<T>(`/api/refunds${path}`, { method: 'POST', body: JSON.stringify(body) });
}

/** Who the refund agent sees behind the session, and whether that caller may approve. */
export function getCaller(): Promise<Caller> {
  return requestRefunds<Caller>('/me');
}

/** The newest refunds of the signed-in user. */
export async function listRefunds(limit = 20): Promise<RefundListItem[]> {
  const response = await requestRefunds<RefundList>(`?limit=${limit}`);
  return response.items;
}

/** One refund run with its steps; the agent answers 404 for a run of someone else. */
export function getRefund(runId: string): Promise<RefundRun> {
  return requestRefunds<RefundRun>(`/${encodeURIComponent(runId)}`);
}

/** Files a refund request; the agent works on it in the background. */
export function createRefund(text: string): Promise<RefundAccepted> {
  return sendRefunds<RefundAccepted>('', { text } satisfies NewRefund);
}

/** The refunds that wait for an approver. */
export async function listApprovals(limit = 50): Promise<ApprovalItem[]> {
  const response = await requestRefunds<ApprovalList>(`/approvals?limit=${limit}`);
  return response.items;
}

/** Approves or rejects a waiting refund. */
export function decideApproval(runId: string, decision: ApprovalDecision): Promise<unknown> {
  return sendRefunds(`/${encodeURIComponent(runId)}/approval`, decision);
}

/** The public counts; the BFF calls the agent with its own client token, so no sign-in is needed. */
export function getSummary(): Promise<RefundSummary> {
  return requestJson<RefundSummary>('/api/summary');
}

import { requestJson } from './bffClient';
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

/** Reads from the refund endpoints, with the token of the user behind the session. */
function requestRefunds<T>(path: string): Promise<T> {
  return requestJson<T>(`/api/refunds${path}`);
}

/** Sends a change to the refund endpoints. */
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

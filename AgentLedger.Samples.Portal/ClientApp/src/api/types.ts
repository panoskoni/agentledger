/**
 * The types of the refund agent's API, under the names the app uses. They are generated from its
 * OpenAPI document, so a change of the API that the app does not follow fails the type check.
 */
export type {
  ApprovalItemResponse as ApprovalItem,
  ApprovalListResponse as ApprovalList,
  CallerResponse as Caller,
  CreateRefundRequest as NewRefund,
  DecideRefundRequest as ApprovalDecision,
  RefundAcceptedResponse as RefundAccepted,
  RefundListItemResponse as RefundListItem,
  RefundListResponse as RefundList,
  RefundResultResponse as RefundResult,
  RefundRunResponse as RefundRun,
  RefundStepResponse as RefundStep,
  RefundSummaryResponse as RefundSummary,
  RunStatus,
  SettlementItemResponse as SettlementItem,
  SettlementListResponse as SettlementList,
  SettlePaymentRequest as PaymentSettlement,
  StepStatus,
} from './generated/refundAgent';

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

import ArrowBackIcon from '@mui/icons-material/ArrowBack';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Card from '@mui/material/Card';
import CardContent from '@mui/material/CardContent';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import type { ReactNode } from 'react';
import { Link as RouterLink, useParams } from 'react-router';

import { HttpError } from '../api/bffClient';
import type { RefundResult, RefundRun } from '../api/types';
import { Loading } from '../components/Loading';
import { QueryError } from '../components/QueryError';
import { RunStatusChip } from '../components/StatusChip';
import { StepTimeline } from '../components/StepTimeline';
import { useCaller, useRefund } from '../hooks/queries';
import { formatAmount, formatDateTime, formatRelative } from '../utils/format';
import { isActive } from '../utils/status';

/** One refund: its status, its result and the steps the agent took. */
export function RefundDetailsPage() {
  const { runId = '' } = useParams();
  const refund = useRefund(runId);

  return (
    <Stack spacing={3}>
      <title>Refund details · AgentLedger</title>
      <Box>
        <Button component={RouterLink} to="/refunds" startIcon={<ArrowBackIcon />} sx={{ ml: -1 }}>
          My refunds
        </Button>
      </Box>
      <Typography variant="h1" component="h1">
        Refund request
      </Typography>
      {refund.isPending && <Loading label="Loading the refund…" />}
      {refund.isError &&
        (refund.error instanceof HttpError && refund.error.status === 404 ? (
          <Alert severity="warning">This refund does not exist, or it is not one of yours.</Alert>
        ) : (
          <QueryError error={refund.error} onRetry={() => void refund.refetch()} />
        ))}
      {refund.data && <RefundDetails run={refund.data} />}
    </Stack>
  );
}

function RefundDetails({ run }: { run: RefundRun }) {
  const caller = useCaller(true);
  const active = isActive(run.status);

  return (
    <>
      <Card component="section" aria-labelledby="overview-title">
        <CardContent>
          <Stack
            direction="row"
            spacing={2}
            sx={{ alignItems: 'center', justifyContent: 'space-between', mb: 2 }}
          >
            <Typography id="overview-title" variant="h2" component="h2">
              Overview
            </Typography>
            {/* Announced when it changes, since the page polls while the run moves. */}
            <Box role="status" aria-live="polite" sx={{ display: 'flex', gap: 1 }}>
              <Box component="span" sx={visuallyHidden}>
                Status:
              </Box>
              <RunStatusChip status={run.status} size="medium" />
            </Box>
          </Stack>
          <Box component="dl" sx={fieldListSx}>
            <Field label="Request">{run.text}</Field>
            <Field label="Requested by">{run.requestedBy}</Field>
            <Field label="Filed">{formatDateTime(run.createdAt)}</Field>
            <Field label="Last update">{formatDateTime(run.updatedAt)}</Field>
            {run.waitUntil && run.status === 'Waiting' && (
              <Field label="Approval deadline">
                {formatDateTime(run.waitUntil)} ({formatRelative(run.waitUntil)})
              </Field>
            )}
          </Box>
          {active && (
            <Typography variant="body2" color="text.secondary" sx={{ mt: 2 }}>
              This page updates by itself while the refund is running or waiting.
            </Typography>
          )}
          {run.status === 'OutcomeUnknown' && (
            <Typography variant="body2" color="text.secondary" sx={{ mt: 2 }}>
              This page updates by itself within half a minute after the payment was settled.
            </Typography>
          )}
          {run.status === 'OutcomeUnknown' && caller.data?.canApprove && (
            <Button component={RouterLink} to="/approvals" variant="outlined" sx={{ mt: 2 }}>
              Settle in Approvals
            </Button>
          )}
          {run.status === 'Waiting' && caller.data?.canApprove && (
            <Button component={RouterLink} to="/approvals" variant="outlined" sx={{ mt: 2 }}>
              Decide in Approvals
            </Button>
          )}
        </CardContent>
      </Card>

      {run.result && <ResultCard result={run.result} />}
      {run.error && (
        <Alert severity="error">
          The run stopped with <strong>{run.error}</strong>.
          {run.status === 'OutcomeUnknown' &&
            ' Nobody can tell yet whether the payment took effect; an approver settles it with the payment provider.'}
        </Alert>
      )}

      <Card component="section" aria-labelledby="steps-title">
        <CardContent>
          <Typography id="steps-title" variant="h2" component="h2" sx={{ mb: 2 }}>
            Steps
          </Typography>
          <StepTimeline steps={run.steps} />
        </CardContent>
      </Card>
    </>
  );
}

function ResultCard({ result }: { result: RefundResult }) {
  const refunded = result.outcome === 'Refunded';

  return (
    <Card component="section" aria-labelledby="result-title">
      <CardContent>
        <Typography id="result-title" variant="h2" component="h2" sx={{ mb: 2 }}>
          Result
        </Typography>
        <Alert severity={refunded ? 'success' : 'info'} sx={{ mb: 2 }}>
          {refunded
            ? `Refunded ${formatAmount(result.amount)} for ${result.orderId}.`
            : `Not refunded: ${result.orderId}, ${formatAmount(result.amount)}.`}
        </Alert>
        <Box component="dl" sx={fieldListSx}>
          <Field label="Order">{result.orderId}</Field>
          <Field label="Amount">{formatAmount(result.amount)}</Field>
          {result.chargeId && <Field label="Charge">{result.chargeId}</Field>}
          <Field label="Explanation">{result.explanation}</Field>
        </Box>
      </CardContent>
    </Card>
  );
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <>
      <Typography component="dt" variant="body2">
        {label}
      </Typography>
      <Typography component="dd">{children}</Typography>
    </>
  );
}

const fieldListSx = {
  m: 0,
  display: 'grid',
  gridTemplateColumns: { xs: '1fr', sm: '160px 1fr' },
  columnGap: 2,
  rowGap: { xs: 0.5, sm: 1.5 },
  '& dt': { color: 'text.secondary' },
  '& dd': { m: 0, mb: { xs: 1.5, sm: 0 }, overflowWrap: 'anywhere' },
} as const;

const visuallyHidden = {
  position: 'absolute',
  width: '1px',
  height: '1px',
  overflow: 'hidden',
  clip: 'rect(0 0 0 0)',
  whiteSpace: 'nowrap',
} as const;

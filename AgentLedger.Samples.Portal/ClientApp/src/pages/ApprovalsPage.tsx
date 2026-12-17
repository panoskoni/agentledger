import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Card from '@mui/material/Card';
import CardActions from '@mui/material/CardActions';
import CardContent from '@mui/material/CardContent';
import Link from '@mui/material/Link';
import Snackbar from '@mui/material/Snackbar';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useId, useState } from 'react';
import { Link as RouterLink } from 'react-router';

import type { ApprovalItem } from '../api/types';
import { Loading } from '../components/Loading';
import { QueryError } from '../components/QueryError';
import { useApprovals, useCaller, useDecideApproval } from '../hooks/queries';
import { formatDateTime, formatRelative } from '../utils/format';

/** The refunds that wait for an approver, for the callers the agent lists as approvers. */
export function ApprovalsPage() {
  const caller = useCaller(true);
  const canApprove = caller.data?.canApprove ?? false;
  const approvals = useApprovals(canApprove);
  const [notice, setNotice] = useState<string | null>(null);

  return (
    <Stack spacing={3}>
      <title>Approvals · AgentLedger</title>
      <Typography variant="h1" component="h1">
        Approvals
      </Typography>
      {caller.isPending && <Loading label="Checking your access…" />}
      {caller.isError && <QueryError error={caller.error} onRetry={() => void caller.refetch()} />}
      {caller.isSuccess && !canApprove && (
        <Alert severity="info">Only approvers can see the refunds that wait for an approval.</Alert>
      )}
      {canApprove && (
        <>
          <Typography color="text.secondary">
            These refunds are above the approval threshold. Each one waits for a decision until its
            deadline, and then expires.
          </Typography>
          {approvals.isPending && <Loading label="Loading the waiting refunds…" />}
          {approvals.isError && (
            <QueryError error={approvals.error} onRetry={() => void approvals.refetch()} />
          )}
          {approvals.data?.length === 0 && (
            <Alert severity="success">No refund is waiting for an approval.</Alert>
          )}
          {approvals.data && approvals.data.length > 0 && (
            <Stack component="ul" spacing={2} sx={{ listStyle: 'none', m: 0, p: 0 }}>
              {approvals.data.map((item) => (
                <li key={item.runId}>
                  <ApprovalCard item={item} onDecided={setNotice} />
                </li>
              ))}
            </Stack>
          )}
        </>
      )}
      <Snackbar
        open={notice !== null}
        autoHideDuration={5000}
        onClose={() => setNotice(null)}
        message={notice}
      />
    </Stack>
  );
}

function ApprovalCard({
  item,
  onDecided,
}: {
  item: ApprovalItem;
  onDecided: (notice: string) => void;
}) {
  const [comment, setComment] = useState('');
  const decide = useDecideApproval();
  const titleId = useId();

  const submit = (approved: boolean) => {
    const trimmed = comment.trim();
    decide.mutate(
      {
        runId: item.runId,
        decision: trimmed ? { approved, comment: trimmed } : { approved },
      },
      {
        onSuccess: () => {
          onDecided(approved ? 'The refund was approved.' : 'The refund was rejected.');
        },
      },
    );
  };

  return (
    <Card component="article" aria-labelledby={titleId}>
      <CardContent>
        <Typography id={titleId} variant="h2" component="h2" sx={{ overflowWrap: 'anywhere' }}>
          {item.text}
        </Typography>
        <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
          Requested by {item.requestedBy}, {formatDateTime(item.createdAt)} ·{' '}
          <Link component={RouterLink} to={`/refunds/${item.runId}`}>
            Details
          </Link>
        </Typography>
        <Box
          sx={{
            mt: 2,
            p: 1.5,
            borderRadius: 1,
            bgcolor: 'action.hover',
            borderLeft: 3,
            borderColor: 'warning.main',
          }}
        >
          <Typography>{item.request}</Typography>
          {item.waitUntil && (
            <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
              Decide by {formatDateTime(item.waitUntil)} ({formatRelative(item.waitUntil)})
            </Typography>
          )}
        </Box>
        <TextField
          label="Comment (optional)"
          value={comment}
          onChange={(event) => setComment(event.target.value)}
          fullWidth
          multiline
          minRows={1}
          sx={{ mt: 2 }}
        />
        {decide.isError && (
          <Box sx={{ mt: 2 }}>
            <QueryError error={decide.error} />
          </Box>
        )}
      </CardContent>
      <CardActions sx={{ px: 2, pb: 2 }}>
        <Button
          variant="contained"
          disabled={decide.isPending}
          loading={decide.isPending && decide.variables.decision.approved}
          onClick={() => submit(true)}
        >
          Approve
        </Button>
        <Button
          variant="outlined"
          color="error"
          disabled={decide.isPending}
          loading={decide.isPending && !decide.variables.decision.approved}
          onClick={() => submit(false)}
        >
          Reject
        </Button>
      </CardActions>
    </Card>
  );
}

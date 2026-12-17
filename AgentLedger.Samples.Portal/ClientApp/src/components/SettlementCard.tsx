import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Card from '@mui/material/Card';
import CardContent from '@mui/material/CardContent';
import FormControl from '@mui/material/FormControl';
import FormControlLabel from '@mui/material/FormControlLabel';
import FormHelperText from '@mui/material/FormHelperText';
import FormLabel from '@mui/material/FormLabel';
import Link from '@mui/material/Link';
import Radio from '@mui/material/Radio';
import RadioGroup from '@mui/material/RadioGroup';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useId, useState, type SubmitEvent } from 'react';
import { Link as RouterLink } from 'react-router';

import type { PaymentSettlement, SettlementItem } from '../api/types';
import { useSettlePayment } from '../hooks/queries';
import { formatDateTime, formatRelative } from '../utils/format';
import { QueryError } from './QueryError';

/** What the approver found at the payment provider; nothing is chosen for them. */
type Finding = 'charged' | 'notCharged' | null;

/** One refund whose payment is unknown, and the form that says whether it was made. */
export function SettlementCard({
  item,
  onSettled,
}: {
  item: SettlementItem;
  onSettled: (notice: string) => void;
}) {
  const [finding, setFinding] = useState<Finding>(null);
  const [chargeId, setChargeId] = useState('');
  const [reason, setReason] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const settle = useSettlePayment();
  const titleId = useId();
  const findingId = useId();

  const choose = (value: Finding) => {
    setFinding(value);
    // The fields of the other answer were not filled in yet. A refusal stays in view, because it can
    // name the charge to settle with.
    setSubmitted(false);
  };

  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    setSubmitted(true);
    const settlement = toSettlement(finding, chargeId.trim(), reason.trim());
    if (!settlement) {
      return;
    }

    settle.mutate(
      { runId: item.runId, settlement },
      {
        onSuccess: () => {
          onSettled(
            settlement.tookEffect
              ? 'The payment was settled. The refund goes on with its charge.'
              : 'The payment was settled. The refund ends as failed.',
          );
        },
      },
    );
  };

  return (
    <Card component="article" aria-labelledby={titleId}>
      <CardContent>
        <Typography id={titleId} variant="h3" component="h3" sx={{ overflowWrap: 'anywhere' }}>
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
            borderColor: 'error.main',
          }}
        >
          {item.approvedRequest && <Typography>Approved: {item.approvedRequest}</Typography>}
          <Typography>
            Look the charge up at the payment provider by this idempotency key:
          </Typography>
          <Typography component="code" sx={{ fontFamily: 'monospace', overflowWrap: 'anywhere' }}>
            {item.idempotencyKey}
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
            Unknown since {formatDateTime(item.unknownSince)} ({formatRelative(item.unknownSince)})
          </Typography>
        </Box>
        <Box component="form" noValidate onSubmit={submit} sx={{ mt: 2 }}>
          <Stack spacing={2}>
            <FormControl error={submitted && finding === null}>
              <FormLabel id={findingId}>What did you find?</FormLabel>
              <RadioGroup
                aria-labelledby={findingId}
                value={finding ?? ''}
                onChange={(_, value) => choose(value as Finding)}
              >
                <FormControlLabel value="charged" control={<Radio />} label="I found the charge" />
                <FormControlLabel
                  value="notCharged"
                  control={<Radio />}
                  label="No charge was made"
                />
              </RadioGroup>
              {submitted && finding === null && (
                <FormHelperText>Choose what you found.</FormHelperText>
              )}
            </FormControl>
            {finding === 'charged' && (
              <TextField
                label="Charge id"
                value={chargeId}
                onChange={(event) => setChargeId(event.target.value)}
                required
                error={submitted && chargeId.trim() === ''}
                helperText={
                  submitted && chargeId.trim() === ''
                    ? 'Enter the id of the charge.'
                    : 'The refund goes on with this charge and is not paid again.'
                }
              />
            )}
            {finding === 'notCharged' && (
              <TextField
                label="Reason"
                value={reason}
                onChange={(event) => setReason(event.target.value)}
                required
                multiline
                error={submitted && reason.trim() === ''}
                helperText={
                  submitted && reason.trim() === ''
                    ? 'Say how you know that no charge was made.'
                    : 'The refund ends as failed, and that cannot be changed. The payment API is asked first.'
                }
              />
            )}
            {settle.isError && <QueryError error={settle.error} />}
            <Box>
              <Button type="submit" variant="contained" loading={settle.isPending}>
                Settle payment
              </Button>
            </Box>
          </Stack>
        </Box>
      </CardContent>
    </Card>
  );
}

/** The request for what the approver found, or nothing while the form is incomplete. */
function toSettlement(
  finding: Finding,
  chargeId: string,
  reason: string,
): PaymentSettlement | null {
  if (finding === 'charged' && chargeId) {
    return { tookEffect: true, chargeId };
  }

  return finding === 'notCharged' && reason ? { tookEffect: false, reason } : null;
}

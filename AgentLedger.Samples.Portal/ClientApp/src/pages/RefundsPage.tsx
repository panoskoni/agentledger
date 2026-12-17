import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Card from '@mui/material/Card';
import CardContent from '@mui/material/CardContent';
import List from '@mui/material/List';
import ListItemButton from '@mui/material/ListItemButton';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { useState, type SubmitEvent } from 'react';
import { Link as RouterLink, useNavigate } from 'react-router';

import { Loading } from '../components/Loading';
import { QueryError } from '../components/QueryError';
import { RunStatusChip } from '../components/StatusChip';
import { useCreateRefund, useRefunds } from '../hooks/queries';
import { formatDateTime, formatRelative } from '../utils/format';

/** The demo orders of the refund agent, one per path through the workflow. */
const examples = [
  {
    label: 'order-1001 · 40 EUR',
    hint: 'Refunded at once',
    text: 'Please refund 40 EUR for order-1001, the parcel arrived damaged.',
  },
  {
    label: 'order-1002 · 60 EUR',
    hint: 'The crash demo order',
    text: 'Please refund 60 EUR for order-1002, the parcel arrived empty.',
  },
  {
    label: 'order-1003 · 450 EUR',
    hint: 'Needs an approval',
    text: 'Please refund 450 EUR for order-1003, the jacket does not fit.',
  },
  {
    label: 'order-1004 · 80 EUR',
    hint: 'The payment stays unknown',
    text: 'Please refund 80 EUR for order-1004, the lamp never arrived.',
  },
];

/** The refunds of the signed-in user and the form to file a new one. */
export function RefundsPage() {
  return (
    <Stack spacing={4}>
      <title>My refunds · AgentLedger</title>
      <Typography variant="h1" component="h1">
        My refunds
      </Typography>
      <NewRefundForm />
      <RefundList />
    </Stack>
  );
}

function NewRefundForm() {
  const [text, setText] = useState('');
  const [touched, setTouched] = useState(false);
  const createRefund = useCreateRefund();
  const navigate = useNavigate();
  const missing = text.trim().length === 0;

  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    setTouched(true);
    if (missing) {
      return;
    }

    createRefund.mutate(text.trim(), {
      onSuccess: (accepted) => void navigate(`/refunds/${accepted.runId}`),
    });
  };

  return (
    <Card component="section" aria-labelledby="new-refund-title">
      <CardContent>
        <Typography id="new-refund-title" variant="h2" component="h2" gutterBottom>
          New refund request
        </Typography>
        <Box component="form" noValidate onSubmit={submit}>
          <Stack spacing={2}>
            <Box role="group" aria-labelledby="examples-label">
              <Typography id="examples-label" variant="body2" color="text.secondary" sx={{ mb: 1 }}>
                Start from an example
              </Typography>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1}>
                {examples.map((example) => (
                  <Button
                    key={example.label}
                    variant="outlined"
                    onClick={() => setText(example.text)}
                    sx={{ flexDirection: 'column', alignItems: 'flex-start', py: 1 }}
                  >
                    <span>{example.label}</span>
                    <Typography component="span" variant="caption" color="text.secondary">
                      {example.hint}
                    </Typography>
                  </Button>
                ))}
              </Stack>
            </Box>
            <TextField
              label="Your request"
              value={text}
              onChange={(event) => setText(event.target.value)}
              onBlur={() => setTouched(true)}
              required
              multiline
              minRows={3}
              error={touched && missing}
              helperText={
                touched && missing
                  ? 'Write what to refund, for example the order and the amount.'
                  : 'Name the order and the amount in EUR, and say why.'
              }
            />
            {createRefund.isError && <QueryError error={createRefund.error} />}
            <Box>
              <Button type="submit" variant="contained" loading={createRefund.isPending}>
                Send request
              </Button>
            </Box>
          </Stack>
        </Box>
      </CardContent>
    </Card>
  );
}

function RefundList() {
  const refunds = useRefunds();

  return (
    <Box component="section" aria-labelledby="refund-list-title">
      <Typography id="refund-list-title" variant="h2" component="h2" sx={{ mb: 2 }}>
        Requests
      </Typography>
      {refunds.isPending && <Loading label="Loading your refunds…" />}
      {refunds.isError && (
        <QueryError error={refunds.error} onRetry={() => void refunds.refetch()} />
      )}
      {refunds.data?.length === 0 && (
        <Alert severity="info">You have not filed a refund request yet.</Alert>
      )}
      {refunds.data && refunds.data.length > 0 && (
        <Card>
          <List disablePadding aria-label="My refund requests">
            {refunds.data.map((refund, index) => (
              <li key={refund.runId}>
                <ListItemButton
                  component={RouterLink}
                  to={`/refunds/${refund.runId}`}
                  divider={index < refunds.data.length - 1}
                  sx={{ gap: 2, py: 1.5 }}
                >
                  <Box sx={{ flexGrow: 1, minWidth: 0 }}>
                    <Typography sx={{ overflowWrap: 'anywhere' }}>{refund.text}</Typography>
                    <Typography variant="body2" color="text.secondary">
                      <time dateTime={refund.createdAt} title={formatDateTime(refund.createdAt)}>
                        Filed {formatRelative(refund.createdAt)}
                      </time>
                    </Typography>
                  </Box>
                  <RunStatusChip status={refund.status} />
                  <ChevronRightIcon aria-hidden color="action" />
                </ListItemButton>
              </li>
            ))}
          </List>
        </Card>
      )}
    </Box>
  );
}

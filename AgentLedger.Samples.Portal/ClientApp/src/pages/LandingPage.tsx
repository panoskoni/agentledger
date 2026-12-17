import FactCheckIcon from '@mui/icons-material/FactCheck';
import HistoryEduIcon from '@mui/icons-material/HistoryEdu';
import VerifiedUserIcon from '@mui/icons-material/VerifiedUser';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Card from '@mui/material/Card';
import CardContent from '@mui/material/CardContent';
import Skeleton from '@mui/material/Skeleton';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import type { ReactElement } from 'react';
import { Link as RouterLink } from 'react-router';

import { signIn } from '../api/bffClient';
import type { RefundSummary } from '../api/types';
import { useSummary } from '../hooks/queries';
import { useSession } from '../hooks/session';

const points: { icon: ReactElement; title: string; text: string }[] = [
  {
    icon: <HistoryEduIcon />,
    title: 'Every step is journaled',
    text: 'The agent records each step before it moves on, so a restart continues where it stopped instead of starting over.',
  },
  {
    icon: <VerifiedUserIcon />,
    title: 'A refund is paid once',
    text: 'A payment whose answer was lost is checked with the payment provider, never charged a second time.',
  },
  {
    icon: <FactCheckIcon />,
    title: 'People approve the big ones',
    text: 'A refund above the threshold waits for an approver, with a deadline, and goes on once someone decides.',
  },
];

const counts: { key: keyof Omit<RefundSummary, 'sampleSize'>; label: string }[] = [
  { key: 'total', label: 'Requests' },
  { key: 'running', label: 'Running' },
  { key: 'waiting', label: 'Waiting for approval' },
  { key: 'completed', label: 'Completed' },
  { key: 'failed', label: 'Failed' },
  { key: 'outcomeUnknown', label: 'Outcome unknown' },
  { key: 'expired', label: 'Expired' },
];

/** The public page: what AgentLedger does, the latest counts and the way in. */
export function LandingPage() {
  const session = useSession();
  const signedIn = session.data?.signedIn ?? false;

  return (
    <Stack spacing={6}>
      <title>AgentLedger Refund Portal</title>
      <Box component="section" aria-labelledby="landing-title" sx={{ maxWidth: 720 }}>
        <Typography id="landing-title" variant="h1" component="h1" gutterBottom>
          Refunds that survive a crash
        </Typography>
        <Typography variant="body1" color="text.secondary" sx={{ fontSize: '1.125rem', mb: 3 }}>
          File a refund request and watch the refund agent work through it, step by step.
          AgentLedger keeps a journal of every step, so the agent picks up where it left off.
        </Typography>
        {session.isError && !signedIn && (
          <Alert
            severity="error"
            sx={{ mb: 2 }}
            action={
              <Button color="inherit" size="small" onClick={() => void session.refetch()}>
                Try again
              </Button>
            }
          >
            Your sign-in could not be checked right now.
          </Alert>
        )}
        {signedIn ? (
          <Button variant="contained" size="large" component={RouterLink} to="/refunds">
            Go to my refunds
          </Button>
        ) : (
          !session.isPending && (
            <Button variant="contained" size="large" onClick={() => signIn('/refunds')}>
              Sign in
            </Button>
          )
        )}
      </Box>

      <Box component="section" aria-labelledby="points-title">
        <Typography id="points-title" variant="h2" component="h2" sx={{ mb: 2 }}>
          What AgentLedger does
        </Typography>
        <Box
          component="ul"
          sx={{
            listStyle: 'none',
            m: 0,
            p: 0,
            display: 'grid',
            gap: 2,
            gridTemplateColumns: { xs: '1fr', md: 'repeat(3, 1fr)' },
          }}
        >
          {points.map((point) => (
            <Card component="li" key={point.title}>
              <CardContent>
                <Box aria-hidden sx={{ color: 'primary.main', mb: 1 }}>
                  {point.icon}
                </Box>
                <Typography variant="h3" component="h3" gutterBottom>
                  {point.title}
                </Typography>
                <Typography variant="body2" color="text.secondary">
                  {point.text}
                </Typography>
              </CardContent>
            </Card>
          ))}
        </Box>
      </Box>

      <Box component="section" aria-labelledby="summary-title">
        <Typography id="summary-title" variant="h2" component="h2" sx={{ mb: 2 }}>
          The latest refunds
        </Typography>
        <SummaryCounts />
      </Box>
    </Stack>
  );
}

function SummaryCounts() {
  const summary = useSummary();

  if (summary.isError) {
    return <Alert severity="info">The counts are not available right now.</Alert>;
  }

  return (
    <>
      <Box
        component="dl"
        sx={{
          m: 0,
          display: 'grid',
          gap: 2,
          gridTemplateColumns: { xs: 'repeat(2, 1fr)', sm: 'repeat(4, 1fr)', md: 'repeat(7, 1fr)' },
        }}
      >
        {counts.map((count) => (
          <Card key={count.key} sx={{ p: 2 }}>
            <Typography component="dt" variant="body2" color="text.secondary">
              {count.label}
            </Typography>
            <Typography component="dd" sx={{ m: 0, fontSize: '1.75rem', fontWeight: 600 }}>
              {summary.data ? summary.data[count.key] : <Skeleton width={40} />}
            </Typography>
          </Card>
        ))}
      </Box>
      {summary.data && (
        <Typography variant="body2" color="text.secondary" sx={{ mt: 1.5 }}>
          Counted over the latest {summary.data.sampleSize} requests of all users.
        </Typography>
      )}
    </>
  );
}

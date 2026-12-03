import CheckCircleIcon from '@mui/icons-material/CheckCircle';
import ErrorIcon from '@mui/icons-material/Error';
import HelpIcon from '@mui/icons-material/Help';
import HourglassTopIcon from '@mui/icons-material/HourglassTop';
import PendingIcon from '@mui/icons-material/Pending';
import TimerOffIcon from '@mui/icons-material/TimerOff';
import Box from '@mui/material/Box';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import type { ReactElement } from 'react';

import type { RefundStep } from '../api/types';
import { formatDateTime, formatRelative } from '../utils/format';
import { stepStatusLook, type StatusTone } from '../utils/status';
import { StepStatusChip } from './StatusChip';

const icons: Record<string, ReactElement> = {
  Started: <PendingIcon />,
  Waiting: <HourglassTopIcon />,
  Completed: <CheckCircleIcon />,
  Failed: <ErrorIcon />,
  OutcomeUnknown: <HelpIcon />,
  Expired: <TimerOffIcon />,
};

const toneColors: Record<StatusTone, string> = {
  default: 'text.disabled',
  info: 'info.main',
  success: 'success.main',
  warning: 'warning.main',
  error: 'error.main',
};

/** The steps of a run in their order, as the journal recorded them. */
export function StepTimeline({ steps }: { steps: RefundStep[] }) {
  if (steps.length === 0) {
    return <Typography color="text.secondary">No step has run yet.</Typography>;
  }

  return (
    <Box component="ol" aria-label="Steps" sx={{ listStyle: 'none', m: 0, p: 0 }}>
      {steps.map((step, index) => (
        <StepItem key={step.sequence} step={step} last={index === steps.length - 1} />
      ))}
    </Box>
  );
}

function StepItem({ step, last }: { step: RefundStep; last: boolean }) {
  const look = stepStatusLook(step.status);

  return (
    <Box component="li" sx={{ display: 'flex', gap: 2 }}>
      <Box
        aria-hidden
        sx={{ display: 'flex', flexDirection: 'column', alignItems: 'center', pt: 0.25 }}
      >
        <Box sx={{ color: toneColors[look.tone], display: 'flex' }}>
          {icons[step.status] ?? <PendingIcon />}
        </Box>
        {!last && <Box sx={{ flexGrow: 1, width: 2, bgcolor: 'divider', my: 0.5 }} />}
      </Box>
      <Box sx={{ pb: last ? 0 : 3, flexGrow: 1, minWidth: 0 }}>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
          <Typography component="h3" variant="h3" sx={{ wordBreak: 'break-word' }}>
            {step.name}
          </Typography>
          <StepStatusChip status={step.status} />
        </Stack>
        <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
          Started {formatDateTime(step.startedAt)}
          {step.completedAt ? ` · ended ${formatDateTime(step.completedAt)}` : ''}
        </Typography>
        {step.request && (
          <Box
            sx={{
              mt: 1,
              p: 1.5,
              borderRadius: 1,
              bgcolor: 'action.hover',
              borderLeft: 3,
              borderColor: 'warning.main',
            }}
          >
            <Typography variant="body2">{step.request}</Typography>
            {step.waitUntil && (
              <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
                Decide by {formatDateTime(step.waitUntil)} ({formatRelative(step.waitUntil)})
              </Typography>
            )}
          </Box>
        )}
      </Box>
    </Box>
  );
}

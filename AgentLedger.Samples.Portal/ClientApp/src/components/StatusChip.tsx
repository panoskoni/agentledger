import Chip from '@mui/material/Chip';

import { runStatusLook, stepStatusLook } from '../utils/status';

interface StatusChipProps {
  status: string;
  size?: 'small' | 'medium';
}

/** The status of a run, in words and colour. */
export function RunStatusChip({ status, size = 'small' }: StatusChipProps) {
  const look = runStatusLook(status);
  return <Chip label={look.label} color={look.tone} size={size} variant="outlined" />;
}

/** The status of a step, in words and colour. */
export function StepStatusChip({ status, size = 'small' }: StatusChipProps) {
  const look = stepStatusLook(status);
  return <Chip label={look.label} color={look.tone} size={size} variant="outlined" />;
}

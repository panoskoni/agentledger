import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';

import { signIn, UnauthorizedError } from '../api/bffClient';

interface QueryErrorProps {
  error: unknown;
  onRetry?: () => void;
}

/**
 * The message of a failed request, with a retry when one can help. An ended session offers the
 * sign-in instead, since a retry would only fail again.
 */
export function QueryError({ error, onRetry }: QueryErrorProps) {
  const message = error instanceof Error ? error.message : 'Something went wrong.';
  let action;
  if (error instanceof UnauthorizedError) {
    action = (
      <Button color="inherit" size="small" onClick={() => signIn()}>
        Sign in
      </Button>
    );
  } else if (onRetry) {
    action = (
      <Button color="inherit" size="small" onClick={onRetry}>
        Try again
      </Button>
    );
  }

  return (
    <Alert severity="error" action={action}>
      {message}
    </Alert>
  );
}

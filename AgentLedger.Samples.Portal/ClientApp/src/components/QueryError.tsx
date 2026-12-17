import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';

import { UnauthorizedError } from '../api/bffClient';
import { useSession } from '../hooks/session';
import { SignInAgain } from './SignInAgain';

interface QueryErrorProps {
  error: unknown;
  /** Reads again; given for a failed read, not for a change, which the user sends again. */
  onRetry?: () => void;
}

/**
 * The message of a failed request, with a retry when one can help. An ended session offers the
 * sign-in instead, since a retry would only fail again.
 */
export function QueryError({ error, onRetry }: QueryErrorProps) {
  const session = useSession();

  if (error instanceof UnauthorizedError) {
    if (onRetry) {
      // The banner above the page says it once for all reads, and they run again after the sign-in.
      return null;
    }

    return session.data?.signedIn ? (
      <Alert severity="info">You are signed in again. Nothing was sent yet; send it again.</Alert>
    ) : (
      <Alert severity="error" action={<SignInAgain color="inherit" size="small" />}>
        {error.message}
      </Alert>
    );
  }

  return (
    <Alert
      severity="error"
      action={
        onRetry && (
          <Button color="inherit" size="small" onClick={onRetry}>
            Try again
          </Button>
        )
      }
    >
      {error instanceof Error ? error.message : 'Something went wrong.'}
    </Alert>
  );
}

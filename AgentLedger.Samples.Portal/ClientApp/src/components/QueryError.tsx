import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';

interface QueryErrorProps {
  error: unknown;
  onRetry?: () => void;
}

/** The message of a failed request, with a retry when one can help. */
export function QueryError({ error, onRetry }: QueryErrorProps) {
  const message = error instanceof Error ? error.message : 'Something went wrong.';
  return (
    <Alert
      severity="error"
      action={
        onRetry ? (
          <Button color="inherit" size="small" onClick={onRetry}>
            Try again
          </Button>
        ) : undefined
      }
    >
      {message}
    </Alert>
  );
}

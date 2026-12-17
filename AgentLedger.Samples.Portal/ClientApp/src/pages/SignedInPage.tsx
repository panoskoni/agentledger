import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { Link as RouterLink } from 'react-router';

/** Where the sign-in in a new tab ends: the page with the form is in the other tab. */
export function SignedInPage() {
  return (
    <Stack spacing={2} sx={{ alignItems: 'flex-start' }}>
      <title>Signed in · AgentLedger</title>
      <Typography variant="h1" component="h1">
        You are signed in again
      </Typography>
      <Typography color="text.secondary">
        Close this tab and go back to the one you came from. What you typed there is still in place.
      </Typography>
      <Button component={RouterLink} to="/refunds" variant="outlined">
        Continue here instead
      </Button>
    </Stack>
  );
}

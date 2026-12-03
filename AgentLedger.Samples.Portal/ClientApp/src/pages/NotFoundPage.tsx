import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { Link as RouterLink } from 'react-router';

/** The page for an address the app does not know. */
export function NotFoundPage() {
  return (
    <Stack spacing={2} sx={{ alignItems: 'flex-start' }}>
      <title>Page not found · AgentLedger</title>
      <Typography variant="h1" component="h1">
        Page not found
      </Typography>
      <Typography color="text.secondary">There is no page at this address.</Typography>
      <Button component={RouterLink} to="/" variant="outlined">
        Back to the start
      </Button>
    </Stack>
  );
}

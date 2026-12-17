import Button from '@mui/material/Button';
import Container from '@mui/material/Container';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';

import { browser } from '../api/bffClient';

/**
 * What a page shows instead of itself when it fails to render. React Router logs the error; the
 * page names none of it, because the user can do nothing with it.
 */
export function PageError() {
  return (
    <Stack role="alert" spacing={2} sx={{ alignItems: 'flex-start' }}>
      <title>Something went wrong · AgentLedger</title>
      <Typography variant="h1" component="h1">
        Something went wrong
      </Typography>
      <Typography color="text.secondary">
        This page could not be shown. Your refunds are safe: the agent works on them without it.
      </Typography>
      <Stack direction="row" spacing={1}>
        <Button variant="contained" onClick={() => browser.reload()}>
          Reload the page
        </Button>
        {/* A full navigation, because the app around the link may be what is broken. */}
        <Button component="a" href="/" variant="outlined">
          Back to the start
        </Button>
      </Stack>
    </Stack>
  );
}

/** The same when the frame of the app fails, so there is no navigation left around it. */
export function AppError() {
  return (
    <Container component="main" maxWidth="lg" sx={{ py: { xs: 3, md: 5 } }}>
      <PageError />
    </Container>
  );
}

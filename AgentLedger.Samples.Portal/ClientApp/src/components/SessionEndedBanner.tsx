import Alert from '@mui/material/Alert';

import { SignInAgain } from './SignInAgain';

/** Tells the user that the session is over while the page under it stays as it is. */
export function SessionEndedBanner() {
  return (
    <Alert severity="warning" action={<SignInAgain color="inherit" size="small" />} sx={{ mb: 3 }}>
      Your session has ended. Sign in again in a new tab and come back; what you typed on this page
      stays.
    </Alert>
  );
}

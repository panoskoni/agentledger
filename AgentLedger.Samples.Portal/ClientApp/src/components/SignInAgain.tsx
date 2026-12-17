import Button, { type ButtonProps } from '@mui/material/Button';

import { signInUrl } from '../api/bffClient';

/**
 * The sign-in after a session ended, in a tab of its own, so the page it is on keeps what the user
 * typed. The new tab ends on a page that sends the user back here.
 */
export function SignInAgain(props: Pick<ButtonProps, 'color' | 'size' | 'variant'>) {
  return (
    <Button component="a" href={signInUrl('/signed-in')} target="_blank" rel="noopener" {...props}>
      Sign in (new tab)
    </Button>
  );
}

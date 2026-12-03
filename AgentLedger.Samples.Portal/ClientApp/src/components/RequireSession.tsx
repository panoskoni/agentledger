import { useEffect } from 'react';
import { Outlet, useLocation } from 'react-router';

import { signIn } from '../api/bffClient';
import { useSession } from '../hooks/queries';
import { Loading } from './Loading';
import { QueryError } from './QueryError';

/** Keeps the pages of a signed-in user behind the sign-in; a visitor goes to the sign-in page. */
export function RequireSession() {
  const session = useSession();
  const location = useLocation();
  const signedOut = session.isSuccess && session.data === null;
  const returnUrl = `${location.pathname}${location.search}`;

  useEffect(() => {
    if (signedOut) {
      signIn(returnUrl);
    }
  }, [signedOut, returnUrl]);

  if (session.isPending) {
    return <Loading label="Checking your sign-in…" />;
  }

  if (session.isError) {
    return <QueryError error={session.error} onRetry={() => void session.refetch()} />;
  }

  if (signedOut) {
    return <Loading label="Taking you to the sign-in…" />;
  }

  return <Outlet />;
}

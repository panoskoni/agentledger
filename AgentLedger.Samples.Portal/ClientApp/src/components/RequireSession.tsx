import { useEffect } from 'react';
import { Outlet, useLocation } from 'react-router';

import { signIn } from '../api/bffClient';
import { useSession } from '../hooks/session';
import { Loading } from './Loading';
import { QueryError } from './QueryError';
import { SessionEndedBanner } from './SessionEndedBanner';

/**
 * Keeps the pages of a signed-in user behind the sign-in; a visitor goes to the sign-in page. When
 * the session ends on an open page, the page stays and a banner above it offers the sign-in.
 */
export function RequireSession() {
  const session = useSession();
  const location = useLocation();
  const signedOut = session.data?.user === null;
  const returnUrl = `${location.pathname}${location.search}`;

  useEffect(() => {
    if (signedOut) {
      signIn(returnUrl);
    }
  }, [signedOut, returnUrl]);

  if (session.isPending) {
    return <Loading label="Checking your sign-in…" />;
  }

  // Not when only the latest read failed: the page under it may hold a form.
  if (!session.data) {
    return <QueryError error={session.error} onRetry={() => void session.refetch()} />;
  }

  if (signedOut) {
    return <Loading label="Taking you to the sign-in…" />;
  }

  return (
    <>
      {!session.data.signedIn && <SessionEndedBanner />}
      <Outlet />
    </>
  );
}

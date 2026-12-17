import { queryOptions, useQuery, type QueryClient } from '@tanstack/react-query';

import { browser, UnauthorizedError } from '../api/bffClient';
import { getSession } from '../api/session';
import type { Session } from '../api/types';

/**
 * The session as this page has seen it. The user stays after their session ended, so a page with a
 * half-written form stays where it is until the same user signed in again.
 */
export interface SessionState {
  /** The user who signed in last; `null` when nobody has since the page was loaded. */
  user: Session | null;
  /** Whether the session of that user still counts. */
  signedIn: boolean;
}

const sessionQuery = queryOptions({
  queryKey: ['session'],
  queryFn: ({ client }) => readSession(client),
  staleTime: 60_000,
  // Whatever its age: the user comes back to this tab right after signing in again in another one.
  refetchOnWindowFocus: 'always',
});

/** The session of the BFF, and what this page remembers of the one before. */
export function useSession() {
  return useQuery(sessionQuery);
}

/**
 * Marks the session as ended, after the BFF or the refund agent refused a call that needs it. The
 * page stays, and {@link useSession} reports the end to whoever offers the sign-in.
 */
export function endSession(client: QueryClient): void {
  client.setQueryData(sessionQuery.queryKey, (state) => state && { ...state, signedIn: false });
}

/**
 * Reads the session again before a change is sent. Somebody else may have signed in from another
 * tab since the page was loaded, and the cookie would send the change in their name.
 */
export async function confirmSession(client: QueryClient): Promise<void> {
  const state = await client.query({ ...sessionQuery, staleTime: 0 });
  if (!state.signedIn) {
    throw new UnauthorizedError();
  }
}

async function readSession(client: QueryClient): Promise<SessionState> {
  const current = await getSession();
  const previous = client.getQueryData(sessionQuery.queryKey);
  if (current === null) {
    return { user: previous?.user ?? null, signedIn: false };
  }

  if (previous?.user && previous.user.subject !== current.subject) {
    // Everything on the page belongs to the previous user. A reload drops all of it at once; until
    // then this query stays open, so nothing is shown or sent in the name of the new user.
    browser.reload();
    return new Promise<never>(() => undefined);
  }

  if (previous?.user && !previous.signedIn) {
    // The reads that failed while the session was over are worth another try.
    void client.invalidateQueries({
      predicate: (query) => query.queryKey[0] !== sessionQuery.queryKey[0],
    });
  }

  return { user: current, signedIn: true };
}

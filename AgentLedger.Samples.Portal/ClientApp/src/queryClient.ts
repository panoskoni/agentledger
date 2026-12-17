import { MutationCache, QueryCache, QueryClient } from '@tanstack/react-query';

import { HttpError, UnauthorizedError } from './api/bffClient';
import { endSession } from './hooks/session';

/** Retries network and server failures; an answer like 401, 403 or 404 does not change on retry. */
function shouldRetry(failureCount: number, error: unknown): boolean {
  if (error instanceof HttpError && error.status < 500) {
    return false;
  }

  return failureCount < 2;
}

/**
 * The query client of the app, with the retry rules above. A 401 ends the session on the page and
 * leaves the page where it is, so no form loses what the user typed. Tests turn the retries of the
 * reads off, so failures show at once.
 */
export function createQueryClient({ retry = true } = {}): QueryClient {
  const onError = (error: unknown) => {
    if (error instanceof UnauthorizedError) {
      endSession(client);
    }
  };
  const client = new QueryClient({
    queryCache: new QueryCache({
      onError: (error, query) => {
        if (!query.meta?.anonymous) {
          onError(error);
        }
      },
    }),
    mutationCache: new MutationCache({ onError }),
    defaultOptions: {
      queries: { retry: retry && shouldRetry, refetchOnWindowFocus: true },
      mutations: { retry: false },
    },
  });

  return client;
}

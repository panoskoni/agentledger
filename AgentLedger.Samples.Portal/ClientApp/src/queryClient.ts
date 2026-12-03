import { QueryClient } from '@tanstack/react-query';

import { HttpError } from './api/bffClient';

/** Retries network and server failures; an answer like 401, 403 or 404 does not change on retry. */
function shouldRetry(failureCount: number, error: unknown): boolean {
  if (error instanceof HttpError && error.status < 500) {
    return false;
  }

  return failureCount < 2;
}

/** The query client of the app, with the retry rules above. */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: { retry: shouldRetry, refetchOnWindowFocus: true },
      mutations: { retry: false },
    },
  });
}

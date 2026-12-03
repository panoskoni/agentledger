import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';

import { alice, aliceClaims, completedRefund, summary, waitingRefund } from './fixtures';

/** A signed-in Alice with two refunds; each test overrides what it is about. */
const defaultHandlers = [
  http.get('/bff/user', () => HttpResponse.json(aliceClaims)),
  http.get('/api/summary', () => HttpResponse.json(summary)),
  http.get('/api/refunds/me', () => HttpResponse.json(alice)),
  http.get('/api/refunds', () => HttpResponse.json({ items: [waitingRefund, completedRefund] })),
];

/** The mocked BFF of the tests. */
export const server = setupServer(...defaultHandlers);

import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { aliceClaims, summary } from '../test/fixtures';
import { server } from '../test/server';
import { browser, HttpError, requestJson, UnauthorizedError } from './bffClient';
import { getSummary, listRefunds } from './refunds';
import { getSession } from './session';

describe('bffFetch', () => {
  // The BFF refuses a call without the anti-forgery header, and the session lives in the cookie.
  it.each([
    { path: '/bff/user', body: aliceClaims, call: getSession },
    { path: '/api/refunds', body: { items: [] }, call: () => listRefunds() },
    { path: '/api/summary', body: summary, call: getSummary },
  ])(
    'bffFetch_GivenACallTo($path)_ShouldSendTheCsrfHeaderAndTheCookie',
    async ({ path, body, call }) => {
      // Arrange
      let csrf: string | null = null;
      server.use(
        http.get(path, ({ request }) => {
          csrf = request.headers.get('X-CSRF');
          return HttpResponse.json(body);
        }),
      );
      // Node's fetch drops the credentials mode from the request, so the call itself is checked.
      const fetchSpy = vi.spyOn(globalThis, 'fetch');

      // Act
      await call();

      // Assert
      expect(csrf).toBe('1');
      expect(fetchSpy).toHaveBeenCalledWith(
        expect.stringContaining(path),
        expect.objectContaining({ credentials: 'include' }),
      );
    },
  );
});

describe('requestJson', () => {
  // A decision may be answered without a body; that is a success, not a parse error.
  it('requestJson_GivenAnEmptyAnswer_ShouldReturnUndefined', async () => {
    // Arrange
    server.use(
      http.post('/api/refunds/run-1/approval', () => new HttpResponse(null, { status: 204 })),
    );

    // Act
    const result = await requestJson('/api/refunds/run-1/approval', {
      method: 'POST',
      body: '{}',
    });

    // Assert
    expect(result).toBeUndefined();
  });

  // A refused decision shows the reason the agent gave, not only a status code.
  it('requestJson_GivenAProblemDetailsAnswer_ShouldThrowWithItsDetail', async () => {
    // Arrange
    server.use(
      http.post('/api/refunds/run-1/approval', () =>
        HttpResponse.json(
          { title: 'Conflict', detail: 'The run does not wait for an approval.' },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    // Act
    const error: unknown = await requestJson('/api/refunds/run-1/approval', {
      method: 'POST',
      body: '{}',
    }).catch((caught: unknown) => caught);

    // Assert
    expect(error).toBeInstanceOf(HttpError);
    expect((error as HttpError).status).toBe(409);
    expect((error as HttpError).message).toBe('The run does not wait for an approval.');
  });
});

describe('getSession', () => {
  // A visitor without a session gets the public pages, not an error.
  it('getSession_GivenNoSession_ShouldReturnNull', async () => {
    // Arrange
    server.use(http.get('/bff/user', () => new HttpResponse(null, { status: 401 })));

    // Act
    const session = await getSession();

    // Assert
    expect(session).toBeNull();
  });

  // The user menu and the sign-out read their values from the claims of the session.
  it('getSession_GivenASession_ShouldReadNameEmailAndLogoutUrl', async () => {
    // Act
    const session = await getSession();

    // Assert
    expect(session).toEqual({
      subject: '1',
      name: 'Alice Smith',
      email: 'AliceSmith@example.com',
      logoutUrl: '/bff/logout?sid=session-1',
    });
  });

  // The BFF refuses a logout without the session id, so a guessed logout URL would not work.
  it('getSession_GivenNoLogoutUrlClaim_ShouldThrow', async () => {
    // Arrange
    const claims = aliceClaims.filter((claim) => claim.type !== 'bff:logout_url');
    server.use(http.get('/bff/user', () => HttpResponse.json(claims)));

    // Act
    const error: unknown = await getSession().catch((caught: unknown) => caught);

    // Assert
    expect(error).toBeInstanceOf(Error);
    expect((error as Error).message).toBe('The session has no logout URL.');
  });
});

describe('listRefunds', () => {
  // An expired session must not leave the user on a page that only shows errors.
  it('listRefunds_GivenAnExpiredSession_ShouldSendTheUserToTheSignIn', async () => {
    // Arrange
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    vi.spyOn(browser, 'currentPath').mockReturnValue('/refunds');
    server.use(http.get('/api/refunds', () => new HttpResponse(null, { status: 401 })));

    // Act
    const error: unknown = await listRefunds().catch((caught: unknown) => caught);

    // Assert
    expect(error).toBeInstanceOf(UnauthorizedError);
    expect(assign).toHaveBeenCalledWith('/bff/login?returnUrl=%2Frefunds');
  });
});

/** A response of the BFF that was not a success. */
export class HttpError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = 'HttpError';
    this.status = status;
  }
}

/** The BFF has no session, or the session's token is no longer accepted. */
export class UnauthorizedError extends HttpError {
  constructor() {
    super(401, 'Your session has ended. Sign in again to continue.');
    this.name = 'UnauthorizedError';
  }
}

/**
 * Full page navigations, kept on one object so tests can replace them; the BFF sign-in and
 * sign-out are server redirects, not routes of the app.
 */
export const browser = {
  assign(url: string): void {
    window.location.assign(url);
  },
  reload(): void {
    window.location.reload();
  },
  currentPath(): string {
    return `${window.location.pathname}${window.location.search}`;
  },
};

/** Starts the sign-in at the identity provider, coming back to the given path afterwards. */
export function signIn(returnUrl: string = browser.currentPath()): void {
  browser.assign(signInUrl(returnUrl));
}

/** The address that starts the sign-in and comes back to the given path afterwards. */
export function signInUrl(returnUrl: string): string {
  return `/bff/login?returnUrl=${encodeURIComponent(returnUrl)}`;
}

/** Ends the session at the BFF and at the identity provider. */
export function signOut(logoutUrl: string): void {
  browser.assign(logoutUrl);
}

/**
 * Calls the BFF on the same origin. The cookie carries the session, and the `X-CSRF` header is
 * the anti-forgery check of the BFF: a cross-site form cannot set it.
 */
export function bffFetch(path: string, init: RequestInit = {}): Promise<Response> {
  const headers = new Headers(init.headers);
  headers.set('X-CSRF', '1');
  if (init.body !== undefined && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  return fetch(path, { ...init, headers, credentials: 'include' });
}

/** Calls the BFF and reads the JSON answer, or throws an {@link HttpError}. */
export async function requestJson<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await bffFetch(path, init);
  if (response.status === 401) {
    throw new UnauthorizedError();
  }

  if (!response.ok) {
    throw new HttpError(response.status, await readProblem(response));
  }

  // A 204, or a 202 without a body, is a success too; json() would throw on the empty body.
  const body = await response.text();
  return (body.length > 0 ? JSON.parse(body) : undefined) as T;
}

/** Reads the title of a problem details answer, or a plain text for the status. */
async function readProblem(response: Response): Promise<string> {
  const contentType = response.headers.get('Content-Type') ?? '';
  if (contentType.includes('json')) {
    try {
      const problem = (await response.json()) as {
        title?: string;
        detail?: string;
        errors?: Record<string, string[]>;
      };
      const firstError = Object.values(problem.errors ?? {})[0]?.[0];
      const message = firstError ?? problem.detail ?? problem.title;
      if (message) {
        return message;
      }
    } catch {
      // The body was not JSON after all; the status text below still says what went wrong.
    }
  }

  return statusMessages[response.status] ?? `The request failed with status ${response.status}.`;
}

const statusMessages: Record<number, string> = {
  403: 'You are not allowed to do this.',
  404: 'Not found.',
  409: 'This refund changed in the meantime. Reload and try again.',
  410: 'This approval has expired.',
};

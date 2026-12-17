import { bffFetch, HttpError } from './bffClient';
import type { Claim, Session } from './types';

/** Reads the session of the BFF; `null` when nobody is signed in. */
export async function getSession(): Promise<Session | null> {
  const response = await bffFetch('/bff/user');
  if (response.status === 401) {
    return null;
  }

  if (!response.ok) {
    throw new HttpError(response.status, 'The sign-in state could not be read.');
  }

  return toSession((await response.json()) as Claim[]);
}

/**
 * Builds the session from the claims. The BFF adds the logout URL with the session id in it, and
 * it refuses a logout without that id, so a missing claim is an error rather than a guess.
 */
function toSession(claims: Claim[]): Session {
  const find = (type: string): string | null => {
    const value = claims.find((claim) => claim.type === type)?.value;
    return typeof value === 'string' && value.length > 0 ? value : null;
  };

  const logoutUrl = find('bff:logout_url');
  if (logoutUrl === null) {
    throw new Error('The session has no logout URL.');
  }

  const subject = find('sub') ?? '';
  return { subject, name: find('name') ?? subject, email: find('email'), logoutUrl };
}

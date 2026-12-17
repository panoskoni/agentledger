import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it, vi, type MockInstance } from 'vitest';

import { browser } from '../api/bffClient';
import { aliceClaims, bobClaims, completedRefund, waitingRefund } from '../test/fixtures';
import { renderAt, returnToTheTab } from '../test/render';
import { server } from '../test/server';

const text = 'Please refund 25 EUR for order-1001, the lid is cracked.';
const bannerText = /^Your session has ended\. Sign in again in a new tab and come back/;

const ended = () => new HttpResponse(null, { status: 401 });

/** Opens the refunds and writes a request without sending it. */
async function writeARequest() {
  const { user } = renderAt('/refunds');
  await screen.findByText(waitingRefund.text);
  const request = screen.getByRole('textbox', { name: /Your request/ });
  await user.type(request, text);
  return { user, request };
}

describe('RequireSession', () => {
  let assign: MockInstance<typeof browser.assign>;
  let reload: MockInstance<typeof browser.reload>;

  beforeEach(() => {
    assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    reload = vi.spyOn(browser, 'reload').mockImplementation(() => undefined);
  });

  // Both reads run on their own whenever the user comes back to the tab, with a form half written.
  it.each([
    { read: '/api/refunds', of: 'the refunds' },
    { read: '/bff/user', of: 'the session' },
  ])(
    'RequireSession_GivenASessionThatEndedBeforeTheReadOf($of)_ShouldKeepTheTextUnderABanner',
    async ({ read }) => {
      // Arrange
      const { request } = await writeARequest();
      server.use(http.get(read, ended));

      // Act
      await returnToTheTab();

      // Assert
      const banner = (await screen.findByText(bannerText)).closest('[role="alert"]');
      expect(
        within(banner as HTMLElement).getByRole('link', { name: 'Sign in (new tab)' }),
      ).toHaveAttribute('href', '/bff/login?returnUrl=%2Fsigned-in');
      expect(screen.getByRole('textbox', { name: /Your request/ })).toBe(request);
      expect(request).toHaveValue(text);
      expect(assign).not.toHaveBeenCalled();
    },
  );

  // A BFF that fails for a moment is no reason to take the page away either.
  it('RequireSession_GivenASessionThatCannotBeReadAgain_ShouldKeepTheText', async () => {
    // Arrange
    const { request } = await writeARequest();
    let asked = false;
    server.use(
      http.get('/bff/user', () => {
        asked = true;
        return new HttpResponse(null, { status: 500 });
      }),
    );

    // Act
    await returnToTheTab();
    await waitFor(() => {
      expect(asked).toBe(true);
    });
    await new Promise((resolve) => setTimeout(resolve, 50));

    // Assert
    expect(screen.getByRole('textbox', { name: /Your request/ })).toBe(request);
    expect(request).toHaveValue(text);
  });

  // The whole point: sign in elsewhere, come back, send what was written before.
  it('RequireSession_WhenTheSameUserSignsInAgain_ShouldRemoveTheBannerAndSendTheText', async () => {
    // Arrange
    let sent: unknown;
    const { user, request } = await writeARequest();
    server.use(http.get('/bff/user', ended), http.get('/api/refunds', ended));
    await returnToTheTab();
    await screen.findByText(bannerText);
    await user.click(screen.getByRole('button', { name: 'Send request' }));
    await screen.findByText('Your session has ended. Sign in again to continue.');
    server.use(
      http.get('/bff/user', () => HttpResponse.json(aliceClaims)),
      http.get('/api/refunds', () => HttpResponse.json({ items: [completedRefund] })),
      http.post('/api/refunds', async ({ request: post }) => {
        sent = await post.json();
        return new HttpResponse(null, { status: 503 });
      }),
    );

    // Act
    await returnToTheTab();

    // Assert
    await waitFor(() => {
      expect(screen.queryByText(bannerText)).not.toBeInTheDocument();
    });
    expect(
      screen.getByText('You are signed in again. Nothing was sent yet; send it again.'),
    ).toBeInTheDocument();
    await waitFor(() => {
      expect(screen.queryByText(waitingRefund.text)).not.toBeInTheDocument();
    });
    expect(request).toHaveValue(text);
    await user.click(screen.getByRole('button', { name: 'Send request' }));
    await waitFor(() => {
      expect(sent).toEqual({ text });
    });
    expect(reload).not.toHaveBeenCalled();
  });

  // The refunds and the text on the page are those of Alice, so Bob must start with a fresh page.
  it('RequireSession_WhenAnotherUserSignsIn_ShouldReloadThePage', async () => {
    // Arrange
    await writeARequest();
    server.use(http.get('/bff/user', ended));
    await returnToTheTab();
    await screen.findByText(bannerText);
    server.use(http.get('/bff/user', () => HttpResponse.json(bobClaims)));

    // Act
    await returnToTheTab();

    // Assert
    await waitFor(() => {
      expect(reload).toHaveBeenCalledOnce();
    });
    expect(screen.queryByText('Bob Smith')).not.toBeInTheDocument();
  });

  // With two windows side by side, the click on Send is the first thing the page hears. The cookie is
  // that of Bob by then, and the request of Alice would be filed in his name.
  it('RequireSession_GivenAnotherUserSignedInBeforeTheSubmit_ShouldReloadInsteadOfSending', async () => {
    // Arrange
    let posted = false;
    const { user } = await writeARequest();
    server.use(
      http.get('/bff/user', () => HttpResponse.json(bobClaims)),
      http.post('/api/refunds', () => {
        posted = true;
        return HttpResponse.json({ runId: waitingRefund.runId }, { status: 202 });
      }),
    );

    // Act
    await user.click(screen.getByRole('button', { name: 'Send request' }));

    // Assert
    await waitFor(() => {
      expect(reload).toHaveBeenCalledOnce();
    });
    expect(posted).toBe(false);
  });

  // The tab of the sign-in has no form; it must send the user back to the one that has.
  it('RequireSession_GivenTheEndOfTheSignInInANewTab_ShouldSendTheUserBackToTheirTab', async () => {
    // Act
    renderAt('/signed-in');

    // Assert
    expect(
      await screen.findByRole('heading', { name: 'You are signed in again' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/^Close this tab and go back/)).toBeInTheDocument();
  });
});

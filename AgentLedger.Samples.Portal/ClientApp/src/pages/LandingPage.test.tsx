import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';

import { aliceClaims } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

describe('LandingPage', () => {
  // The counts come from the public summary, so they show without a sign-in.
  it('LandingPage_ShouldShowTheSummaryCounts', async () => {
    // Act
    renderAt('/');

    // Assert
    expect(
      await screen.findByText('Counted over the latest 12 requests of all users.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Requests').nextElementSibling).toHaveTextContent('12');
    expect(screen.getByText('Completed').nextElementSibling).toHaveTextContent('7');
  });

  // A signed-in user goes straight to their refunds instead of signing in again.
  it('LandingPage_GivenASignedInUser_ShouldOfferTheirRefunds', async () => {
    // Act
    renderAt('/');

    // Assert
    expect(await screen.findByRole('link', { name: 'Go to my refunds' })).toHaveAttribute(
      'href',
      '/refunds',
    );
  });

  // The counts use the token of the portal, so their 401 says nothing about the user's session.
  it('LandingPage_GivenTheCountsAreRefused_ShouldKeepTheUserSignedIn', async () => {
    // Arrange
    server.use(http.get('/api/summary', () => new HttpResponse(null, { status: 401 })));

    // Act
    renderAt('/');

    // Assert
    expect(await screen.findByText('The counts are not available right now.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Alice Smith' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Go to my refunds' })).toBeInTheDocument();
  });

  // A BFF that is down must not leave the page without a way in or a word about what happened.
  it.each([
    { failure: 'a server error', answer: () => new HttpResponse(null, { status: 500 }) },
    { failure: 'a network error', answer: () => HttpResponse.error() },
  ])(
    'LandingPage_GivenTheSignInStateFailsWith($failure)_ShouldShowTheErrorAndStillOfferTheSignIn',
    async ({ answer }) => {
      // Arrange
      server.use(http.get('/bff/user', answer));

      // Act
      renderAt('/');

      // Assert
      expect(
        await screen.findByText('Your sign-in could not be checked right now.'),
      ).toBeInTheDocument();
      expect(
        within(screen.getByRole('main')).getByRole('button', { name: 'Sign in' }),
      ).toBeInTheDocument();
      const navigation = screen.getByRole('navigation', { name: 'Main' });
      expect(within(navigation).getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    },
  );

  // The failure may be brief, so a retry that works shows the signed-in page without a reload.
  it('LandingPage_WhenTheSignInStateIsReadAgainAfterAFailure_ShouldShowTheSignedInPage', async () => {
    // Arrange
    let failing = true;
    server.use(
      http.get('/bff/user', () =>
        failing ? new HttpResponse(null, { status: 500 }) : HttpResponse.json(aliceClaims),
      ),
    );
    const { user } = renderAt('/');
    await screen.findByText('Your sign-in could not be checked right now.');
    failing = false;

    // Act
    await user.click(screen.getByRole('button', { name: 'Try again' }));

    // Assert
    expect(await screen.findByRole('link', { name: 'Go to my refunds' })).toBeInTheDocument();
    expect(
      screen.queryByText('Your sign-in could not be checked right now.'),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Alice Smith' })).toBeInTheDocument();
  });
});

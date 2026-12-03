import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { renderAt } from '../test/render';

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
});

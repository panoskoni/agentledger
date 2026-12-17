import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { browser } from '../api/bffClient';
import { routes } from '../routes';
import { completedRun } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

describe('PageError', () => {
  beforeEach(() => {
    // React and React Router report the error that the tests cause on purpose.
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  // An answer the app cannot show must not leave an empty window: the frame stays, and the way on.
  it('PageError_GivenAPageThatFailsToRender_ShouldKeepTheNavigation', async () => {
    // Arrange
    const reload = vi.spyOn(browser, 'reload').mockImplementation(() => undefined);
    const run = completedRun('run-1');
    server.use(
      http.get('/api/refunds/run-1', () => HttpResponse.json({ ...run, steps: undefined })),
    );
    const { user } = renderAt('/refunds/run-1');

    // Act
    const alert = await screen.findByRole('alert');
    await user.click(within(alert).getByRole('button', { name: 'Reload the page' }));

    // Assert
    expect(
      within(alert).getByRole('heading', { name: 'Something went wrong' }),
    ).toBeInTheDocument();
    expect(alert).not.toHaveTextContent('undefined');
    expect(reload).toHaveBeenCalledOnce();
    await user.click(screen.getByRole('link', { name: 'My refunds' }));
    expect(await screen.findByRole('heading', { name: 'My refunds' })).toBeInTheDocument();
  });

  // When the frame itself fails there is no navigation left, so the message brings the way back.
  it('PageError_GivenAFrameThatFailsToRender_ShouldOfferTheStart', async () => {
    // Arrange
    function BrokenFrame(): never {
      throw new Error('The frame is broken.');
    }
    const broken = routes.map((route) => ({ ...route, element: <BrokenFrame /> }));

    // Act
    renderAt('/', broken);

    // Assert
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByRole('link', { name: 'Back to the start' })).toHaveAttribute(
      'href',
      '/',
    );
    expect(alert).not.toHaveTextContent('The frame is broken.');
  });
});

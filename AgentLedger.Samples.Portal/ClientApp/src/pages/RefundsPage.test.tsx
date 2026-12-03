import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { browser } from '../api/bffClient';
import { completedRefund, completedRun, waitingRefund } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

const newRunId = '0193a1b2-0000-7000-8000-000000000009';

describe('RefundsPage', () => {
  // The list is where a user finds a refund again, so each one shows its text and its status.
  it('RefundsPage_GivenTwoRefunds_ShouldListThemWithTheirStatus', async () => {
    // Act
    renderAt('/refunds');

    // Assert
    const list = await screen.findByRole('list', { name: 'My refund requests' });
    const items = within(list).getAllByRole('link');
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent(waitingRefund.text);
    expect(items[0]).toHaveTextContent('Waiting for approval');
    expect(items[0]).toHaveAttribute('href', `/refunds/${waitingRefund.runId}`);
    expect(items[1]).toHaveTextContent(completedRefund.text);
    expect(items[1]).toHaveTextContent('Completed');
  });

  // A first visit should say there is nothing yet rather than show an empty box.
  it('RefundsPage_GivenNoRefunds_ShouldSayThereAreNone', async () => {
    // Arrange
    server.use(http.get('/api/refunds', () => HttpResponse.json({ items: [] })));

    // Act
    renderAt('/refunds');

    // Assert
    expect(await screen.findByText('You have not filed a refund request yet.')).toBeInTheDocument();
  });

  // The examples are the demo paths; one click must give the exact text the agent understands.
  it('RefundsPage_WhenAnExampleIsChosenAndSent_ShouldFileItAndOpenItsDetails', async () => {
    // Arrange
    let sent: unknown;
    server.use(
      http.post('/api/refunds', async ({ request }) => {
        sent = await request.json();
        return HttpResponse.json({ runId: newRunId }, { status: 202 });
      }),
      http.get(`/api/refunds/${newRunId}`, () => HttpResponse.json(completedRun(newRunId))),
    );
    const { router, user } = renderAt('/refunds');

    // Act
    await user.click(await screen.findByRole('button', { name: /order-1003/ }));
    await user.click(screen.getByRole('button', { name: 'Send request' }));

    // Assert
    await screen.findByRole('heading', { name: 'Refund request' });
    expect(sent).toEqual({
      text: 'Please refund 450 EUR for order-1003, the jacket does not fit.',
    });
    expect(router.state.location.pathname).toBe(`/refunds/${newRunId}`);
  });

  // An empty request would only come back as a validation error from the agent.
  it('RefundsPage_GivenAnEmptyRequest_ShouldNotSendIt', async () => {
    // Arrange
    let posted = false;
    server.use(
      http.post('/api/refunds', () => {
        posted = true;
        return HttpResponse.json({ runId: newRunId }, { status: 202 });
      }),
    );
    const { user } = renderAt('/refunds');

    // Act
    await user.click(await screen.findByRole('button', { name: 'Send request' }));

    // Assert
    expect(screen.getByRole('textbox', { name: /Your request/ })).toBeInvalid();
    expect(posted).toBe(false);
  });

  // A session that ended while the user typed must not throw away the request they wrote.
  it('RefundsPage_GivenAnExpiredSessionWhenSending_ShouldKeepTheTextAndOfferTheSignIn', async () => {
    // Arrange
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    vi.spyOn(browser, 'currentPath').mockReturnValue('/refunds');
    server.use(http.post('/api/refunds', () => new HttpResponse(null, { status: 401 })));
    const { user } = renderAt('/refunds');
    const text = 'Please refund 25 EUR for order-1004, it never arrived.';
    await user.type(await screen.findByRole('textbox', { name: /Your request/ }), text);

    // Act
    await user.click(screen.getByRole('button', { name: 'Send request' }));

    // Assert
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Your session has ended. Sign in again to continue.');
    expect(assign).not.toHaveBeenCalled();
    expect(screen.getByRole('textbox', { name: /Your request/ })).toHaveValue(text);
    await user.click(within(alert).getByRole('button', { name: 'Sign in' }));
    expect(assign).toHaveBeenCalledWith('/bff/login?returnUrl=%2Frefunds');
  });
});

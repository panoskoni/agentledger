import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { pollIntervalMs, unknownOutcomePollIntervalMs } from '../hooks/queries';
import { bob, completedRun, runningRun, unknownRun } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

const runId = '0193a1b2-0000-7000-8000-000000000001';

describe('RefundDetailsPage', () => {
  beforeEach(() => {
    // The clock moves on its own too, so the queries and the waits of the tests still run.
    vi.useFakeTimers({ shouldAdvanceTime: true });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  // The page follows a running refund to its end, then stops asking: a finished run never changes.
  it('RefundDetailsPage_GivenARunThatCompletes_ShouldStopPollingOnceItIsDone', async () => {
    // Arrange
    let calls = 0;
    server.use(
      http.get(`/api/refunds/${runId}`, () => {
        calls += 1;
        return HttpResponse.json(calls === 1 ? runningRun(runId) : completedRun(runId));
      }),
    );

    // Act
    renderAt(`/refunds/${runId}`);
    expect(await screen.findByText('Running')).toBeInTheDocument();
    await vi.advanceTimersByTimeAsync(pollIntervalMs);
    expect(await screen.findByText('Completed')).toBeInTheDocument();
    await vi.advanceTimersByTimeAsync(pollIntervalMs * 5);

    // Assert
    expect(calls).toBe(2);
    expect(screen.getByText(/^Refunded .+ for order-1001\.$/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'pay-refund' })).toBeInTheDocument();
  });

  // A run whose polls start failing keeps its last data, which alone would keep the page polling a
  // broken backend for ever; a retry that works starts the polling again.
  it('RefundDetailsPage_GivenAPollThatFails_ShouldStopPollingUntilARetrySucceeds', async () => {
    // Arrange
    let calls = 0;
    let failing = false;
    server.use(
      http.get(`/api/refunds/${runId}`, () => {
        calls += 1;
        return failing
          ? new HttpResponse(null, { status: 500 })
          : HttpResponse.json(runningRun(runId));
      }),
    );
    const { user } = renderAt(`/refunds/${runId}`);
    expect(await screen.findByText('Running')).toBeInTheDocument();
    failing = true;

    // Act
    await vi.advanceTimersByTimeAsync(pollIntervalMs);
    const retry = await screen.findByRole('button', { name: 'Try again' });
    await vi.advanceTimersByTimeAsync(pollIntervalMs * 5);
    const callsWhileFailing = calls;
    failing = false;
    await user.click(retry);
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    });
    const callsAfterRetry = calls;
    await vi.advanceTimersByTimeAsync(pollIntervalMs);

    // Assert
    expect(callsWhileFailing).toBe(2);
    await waitFor(() => {
      expect(calls).toBeGreaterThan(callsAfterRetry);
    });
  });

  // A waiting run shows the question the approver answers and the deadline.
  it('RefundDetailsPage_GivenAWaitingRun_ShouldShowTheApprovalQuestion', async () => {
    // Arrange
    server.use(
      http.get(`/api/refunds/${runId}`, () =>
        HttpResponse.json({
          ...runningRun(runId),
          status: 'Waiting',
          waitUntil: '2026-12-04T10:00:00Z',
          steps: [
            ...runningRun(runId).steps,
            {
              sequence: 2,
              name: 'approve-refund',
              status: 'Waiting',
              request: 'Refund 450 EUR for order-1003.',
              waitUntil: '2026-12-04T10:00:00Z',
              startedAt: '2026-12-03T09:00:02Z',
            },
          ],
        }),
      ),
    );

    // Act
    renderAt(`/refunds/${runId}`);

    // Assert
    expect(await screen.findByText('Refund 450 EUR for order-1003.')).toBeInTheDocument();
    expect(screen.getByText('Waiting for approval')).toBeInTheDocument();
    expect(screen.getByText('Approval deadline')).toBeInTheDocument();
  });

  // The refund waits for a person without a deadline: the page must still show the settlement, but a
  // tab left open must not ask every 2 seconds for days.
  it('RefundDetailsPage_GivenAnUnknownPayment_ShouldPollSlowlyUntilItIsSettled', async () => {
    // Arrange
    let calls = 0;
    let settled = false;
    server.use(
      http.get(`/api/refunds/${runId}`, () => {
        calls += 1;
        return HttpResponse.json(settled ? completedRun(runId) : unknownRun(runId));
      }),
    );
    renderAt(`/refunds/${runId}`);
    expect(await screen.findByText('Outcome unknown')).toBeInTheDocument();

    // Act
    await vi.advanceTimersByTimeAsync(unknownOutcomePollIntervalMs - pollIntervalMs);
    const callsBeforeTheInterval = calls;
    settled = true;
    await vi.advanceTimersByTimeAsync(pollIntervalMs);

    // Assert
    expect(await screen.findByText('Completed')).toBeInTheDocument();
    expect(callsBeforeTheInterval).toBe(1);
  });

  // An approver who opens the refund from a link finds the way to settle it; its owner does not, as
  // the agent would refuse them.
  it('RefundDetailsPage_GivenAnUnknownPayment_ShouldLeadOnlyAnApproverToTheSettlement', async () => {
    // Arrange
    server.use(http.get(`/api/refunds/${runId}`, () => HttpResponse.json(unknownRun(runId))));

    // Act
    const owner = renderAt(`/refunds/${runId}`);
    expect(await screen.findByText('Outcome unknown')).toBeInTheDocument();
    const offeredToTheOwner = screen.queryByRole('link', { name: 'Settle in Approvals' });
    owner.unmount();
    server.use(http.get('/api/refunds/me', () => HttpResponse.json(bob)));
    renderAt(`/refunds/${runId}`);

    // Assert
    expect(offeredToTheOwner).not.toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Settle in Approvals' })).toHaveAttribute(
      'href',
      '/approvals',
    );
  });

  // The agent answers 404 for a run of someone else, and the page must not hint that it exists.
  it('RefundDetailsPage_GivenAForeignRun_ShouldSayItIsNotFound', async () => {
    // Arrange
    server.use(http.get(`/api/refunds/${runId}`, () => new HttpResponse(null, { status: 404 })));

    // Act
    renderAt(`/refunds/${runId}`);

    // Assert
    expect(
      await screen.findByText('This refund does not exist, or it is not one of yours.'),
    ).toBeInTheDocument();
  });
});

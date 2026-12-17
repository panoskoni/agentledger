import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { browser } from '../api/bffClient';
import type { ApprovalItem } from '../api/types';
import { aliceClaims, approval, bob, bobClaims, unknownPayment } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

describe('ApprovalsPage', () => {
  // Only the agent decides who approves; the page must not offer decisions to anyone else.
  it('ApprovalsPage_GivenACallerWhoCannotApprove_ShouldShowNoRefunds', async () => {
    // Arrange
    let listed = false;
    server.use(
      http.get('/api/refunds/approvals', () => {
        listed = true;
        return HttpResponse.json({ items: [approval] });
      }),
      http.get('/api/refunds/settlements', () => {
        listed = true;
        return HttpResponse.json({ items: [unknownPayment] });
      }),
    );

    // Act
    renderAt('/approvals');

    // Assert
    expect(
      await screen.findByText('Only approvers can see the refunds that wait for an approval.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('article')).not.toBeInTheDocument();
    expect(listed).toBe(false);
  });

  // An approver sees the question and the deadline, and the decision goes out with the comment.
  it('ApprovalsPage_WhenAnApproverApproves_ShouldSendTheDecisionWithTheComment', async () => {
    // Arrange
    let decision: unknown;
    let waiting = [approval];
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: waiting })),
      http.post(`/api/refunds/${approval.runId}/approval`, async ({ request }) => {
        decision = await request.json();
        waiting = [];
        return HttpResponse.json({ runId: approval.runId });
      }),
    );
    const { user } = renderAt('/approvals');
    const card = await screen.findByRole('article', { name: approval.text });

    // Act
    await user.type(within(card).getByRole('textbox', { name: 'Comment (optional)' }), 'Fine');
    await user.click(within(card).getByRole('button', { name: 'Approve' }));

    // Assert
    expect(await screen.findByText('The refund was approved.')).toBeInTheDocument();
    expect(decision).toEqual({ approved: true, comment: 'Fine' });
    expect(await screen.findByText('No refund is waiting for an approval.')).toBeInTheDocument();
  });

  // The API allows an approval without a deadline; the card must not break or invent a date.
  it('ApprovalsPage_GivenAnApprovalWithoutADeadline_ShouldShowTheQuestionAlone', async () => {
    // Arrange
    const open: ApprovalItem = { ...approval, waitUntil: null };
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [open] })),
    );

    // Act
    renderAt('/approvals');

    // Assert
    const card = await screen.findByRole('article', { name: approval.text });
    expect(within(card).getByText('Refund 450 EUR for order-1003.')).toBeInTheDocument();
    expect(within(card).queryByText(/Decide by/)).not.toBeInTheDocument();
  });

  // The two lists are read apart; one that fails must not hide what waits in the other.
  it('ApprovalsPage_GivenSettlementsThatFailToLoad_ShouldStillShowTheApprovals', async () => {
    // Arrange
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [approval] })),
      http.get('/api/refunds/settlements', () => new HttpResponse(null, { status: 500 })),
    );

    // Act
    renderAt('/approvals');

    // Assert
    const settlements = await screen.findByRole('region', { name: 'Unknown payments' });
    expect(
      await within(settlements).findByRole('button', { name: 'Try again' }),
    ).toBeInTheDocument();
    expect(await screen.findByRole('article', { name: approval.text })).toBeInTheDocument();
  });

  // A decision that came too late shows why it was refused, and the card stays for another look.
  it('ApprovalsPage_GivenAnExpiredApproval_ShouldShowWhyTheDecisionFailed', async () => {
    // Arrange
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [approval] })),
      http.post(`/api/refunds/${approval.runId}/approval`, () =>
        HttpResponse.json(
          { title: 'Gone', detail: 'The approval expired.' },
          { status: 410, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );
    const { user } = renderAt('/approvals');
    const card = await screen.findByRole('article', { name: approval.text });

    // Act
    await user.click(within(card).getByRole('button', { name: 'Reject' }));

    // Assert
    expect(await within(card).findByText('The approval expired.')).toBeInTheDocument();
  });

  // An approver whose session ended keeps the comment they wrote, and decides again after signing in.
  it('ApprovalsPage_GivenAnExpiredSessionWhenDeciding_ShouldKeepTheCommentAndOfferTheSignIn', async () => {
    // Arrange
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [approval] })),
      http.post(
        `/api/refunds/${approval.runId}/approval`,
        () => new HttpResponse(null, { status: 401 }),
      ),
    );
    const { user } = renderAt('/approvals');
    const card = await screen.findByRole('article', { name: approval.text });
    const comment = within(card).getByRole('textbox', { name: 'Comment (optional)' });
    await user.type(comment, 'Checked with the customer');

    // Act
    await user.click(within(card).getByRole('button', { name: 'Approve' }));

    // Assert
    const alert = await within(card).findByRole('alert');
    expect(alert).toHaveTextContent('Your session has ended. Sign in again to continue.');
    expect(within(alert).getByRole('link', { name: 'Sign in (new tab)' })).toBeInTheDocument();
    expect(assign).not.toHaveBeenCalled();
    expect(comment).toHaveValue('Checked with the customer');
  });

  // The cookie is that of whoever signed in last, so the approval of Bob would carry another name.
  it('ApprovalsPage_GivenAnotherUserSignedInBeforeTheDecision_ShouldReloadInsteadOfSending', async () => {
    // Arrange
    const reload = vi.spyOn(browser, 'reload').mockImplementation(() => undefined);
    let posted = false;
    server.use(
      http.get('/bff/user', () => HttpResponse.json(bobClaims)),
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [approval] })),
      http.post(`/api/refunds/${approval.runId}/approval`, () => {
        posted = true;
        return HttpResponse.json({ runId: approval.runId });
      }),
    );
    const { user } = renderAt('/approvals');
    const card = await screen.findByRole('article', { name: approval.text });
    server.use(http.get('/bff/user', () => HttpResponse.json(aliceClaims)));

    // Act
    await user.click(within(card).getByRole('button', { name: 'Approve' }));

    // Assert
    await waitFor(() => {
      expect(reload).toHaveBeenCalledOnce();
    });
    expect(posted).toBe(false);
  });
});

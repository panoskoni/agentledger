import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { browser } from '../api/bffClient';
import type { SettlementItem } from '../api/types';
import { aliceClaims, bob, bobClaims, unknownPayment } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

const settlementPath = `/api/refunds/${unknownPayment.runId}/settlement`;

describe('SettlementCard', () => {
  let open: SettlementItem[];

  beforeEach(() => {
    // Bob sees one unknown payment on the approvals page and nothing to approve.
    open = [unknownPayment];
    server.use(
      http.get('/api/refunds/me', () => HttpResponse.json(bob)),
      http.get('/api/refunds/approvals', () => HttpResponse.json({ items: [] })),
      http.get('/api/refunds/settlements', () => HttpResponse.json({ items: open })),
    );
  });

  // The charge is found at the payment provider by its key, so the approver must see that key, and
  // what was approved when somebody approved the refund.
  it('SettlementCard_GivenAnApprovedRefund_ShouldShowTheKeyAndWhatWasApproved', async () => {
    // Arrange
    open = [{ ...unknownPayment, approvedRequest: 'Refund 450 EUR of order order-1003.' }];

    // Act
    renderAt('/approvals');
    const card = await findCard();

    // Assert
    expect(within(card).getByText(unknownPayment.idempotencyKey)).toBeInTheDocument();
    expect(
      within(card).getByText('Approved: Refund 450 EUR of order order-1003.'),
    ).toBeInTheDocument();
  });

  // The charge the approver found goes to the agent, and the settled payment leaves the list.
  it('SettlementCard_WhenTheChargeWasFound_ShouldSendItAndLeaveTheList', async () => {
    // Arrange
    const sent = acceptSettlements();
    const { user } = renderAt('/approvals');
    const card = await findCard();

    // Act
    await user.click(within(card).getByRole('radio', { name: 'I found the charge' }));
    await user.type(within(card).getByRole('textbox', { name: 'Charge id' }), ' ch_7 ');
    await user.click(within(card).getByRole('button', { name: 'Settle payment' }));

    // Assert
    expect(
      await screen.findByText('The payment was settled. The refund goes on with its charge.'),
    ).toBeInTheDocument();
    expect(sent).toEqual([{ tookEffect: true, chargeId: 'ch_7' }]);
    expect(await screen.findByText('No payment has an unknown outcome.')).toBeInTheDocument();
  });

  // Without a charge the refund ends as failed; the reason goes along, as the only record of why.
  it('SettlementCard_WhenNoChargeWasMade_ShouldSendTheReason', async () => {
    // Arrange
    const sent = acceptSettlements();
    const { user } = renderAt('/approvals');
    const card = await findCard();

    // Act
    await user.click(within(card).getByRole('radio', { name: 'No charge was made' }));
    await user.type(within(card).getByRole('textbox', { name: 'Reason' }), 'Not listed');
    await user.click(within(card).getByRole('button', { name: 'Settle payment' }));

    // Assert
    expect(
      await screen.findByText('The payment was settled. The refund ends as failed.'),
    ).toBeInTheDocument();
    expect(sent).toEqual([{ tookEffect: false, reason: 'Not listed' }]);
  });

  // A settlement cannot be taken back, so a click without an answer, a charge or a reason must send
  // nothing and say what is missing.
  it('SettlementCard_GivenAnIncompleteForm_ShouldSendNothingAndSayWhatIsMissing', async () => {
    // Arrange
    const sent = acceptSettlements();
    const { user } = renderAt('/approvals');
    const card = await findCard();
    const submit = within(card).getByRole('button', { name: 'Settle payment' });

    // Act & Assert
    await user.click(submit);
    expect(within(card).getByText('Choose what you found.')).toBeInTheDocument();

    await user.click(within(card).getByRole('radio', { name: 'I found the charge' }));
    await user.click(submit);
    expect(within(card).getByText('Enter the id of the charge.')).toBeInTheDocument();

    await user.click(within(card).getByRole('radio', { name: 'No charge was made' }));
    await user.click(submit);
    expect(within(card).getByText('Say how you know that no charge was made.')).toBeInTheDocument();

    expect(sent).toEqual([]);
  });

  // The payment API knew better. The message names the charge, and it must still be there when the
  // approver switches to the answer that asks for it.
  it('SettlementCard_GivenAChargeThatExistsAfterAll_ShouldKeepItsIdInView', async () => {
    // Arrange
    const detail = 'The payment API lists the charge ch_7 for this refund.';
    server.use(
      http.post(settlementPath, () =>
        HttpResponse.json(
          { title: 'Conflict', detail, chargeId: 'ch_7' },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );
    const { user } = renderAt('/approvals');
    const card = await findCard();
    await user.click(within(card).getByRole('radio', { name: 'No charge was made' }));
    await user.type(within(card).getByRole('textbox', { name: 'Reason' }), 'Not listed');

    // Act
    await user.click(within(card).getByRole('button', { name: 'Settle payment' }));
    await within(card).findByText(detail);
    await user.click(within(card).getByRole('radio', { name: 'I found the charge' }));

    // Assert
    expect(within(card).getByText(detail)).toBeInTheDocument();
    expect(within(card).getByRole('textbox', { name: 'Charge id' })).toHaveValue('');
  });

  // An approver whose session ended keeps what they wrote, and settles after signing in again.
  it('SettlementCard_GivenAnExpiredSession_ShouldKeepTheReasonAndOfferTheSignIn', async () => {
    // Arrange
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    server.use(http.post(settlementPath, () => new HttpResponse(null, { status: 401 })));
    const { user } = renderAt('/approvals');
    const card = await findCard();
    await user.click(within(card).getByRole('radio', { name: 'No charge was made' }));
    const reason = within(card).getByRole('textbox', { name: 'Reason' });
    await user.type(reason, 'Asked the provider');

    // Act
    await user.click(within(card).getByRole('button', { name: 'Settle payment' }));

    // Assert
    const alert = await within(card).findByRole('alert');
    expect(within(alert).getByRole('link', { name: 'Sign in (new tab)' })).toBeInTheDocument();
    expect(assign).not.toHaveBeenCalled();
    expect(reason).toHaveValue('Asked the provider');
  });

  // A settlement cannot be taken back, so it must not go out under the cookie of somebody else who
  // signed in after Bob.
  it('SettlementCard_GivenAnotherUserSignedInBeforeTheSettlement_ShouldReloadInsteadOfSending', async () => {
    // Arrange
    const reload = vi.spyOn(browser, 'reload').mockImplementation(() => undefined);
    server.use(http.get('/bff/user', () => HttpResponse.json(bobClaims)));
    const sent = acceptSettlements();
    const { user } = renderAt('/approvals');
    const card = await findCard();
    await user.click(within(card).getByRole('radio', { name: 'I found the charge' }));
    await user.type(within(card).getByRole('textbox', { name: 'Charge id' }), 'ch_7');
    server.use(http.get('/bff/user', () => HttpResponse.json(aliceClaims)));

    // Act
    await user.click(within(card).getByRole('button', { name: 'Settle payment' }));

    // Assert
    await waitFor(() => {
      expect(reload).toHaveBeenCalledOnce();
    });
    expect(sent).toEqual([]);
  });

  function findCard() {
    return screen.findByRole('article', { name: unknownPayment.text });
  }

  // The agent accepts every settlement and lists the payment no more; returns what it was sent.
  function acceptSettlements(): unknown[] {
    const sent: unknown[] = [];
    server.use(
      http.post(settlementPath, async ({ request }) => {
        sent.push(await request.json());
        open = [];
        return HttpResponse.json({ runId: unknownPayment.runId });
      }),
    );

    return sent;
  }
});

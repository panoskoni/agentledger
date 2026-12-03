import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { browser } from '../api/bffClient';
import { alice, bob, waitingRefund } from '../test/fixtures';
import { renderAt } from '../test/render';
import { server } from '../test/server';

describe('AppLayout', () => {
  // Approvals is a page for approvers only, so the link shows only when the agent says so.
  it('AppLayout_GivenACallerWhoCannotApprove_ShouldHideTheApprovalsLink', async () => {
    // Arrange
    let asked = false;
    server.use(
      http.get('/api/refunds/me', () => {
        asked = true;
        return HttpResponse.json(alice);
      }),
    );

    // Act
    renderAt('/refunds');

    // Assert
    expect(await screen.findByText(waitingRefund.text)).toBeInTheDocument();
    await waitFor(() => {
      expect(asked).toBe(true);
    });
    expect(screen.getByRole('link', { name: 'My refunds' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Approvals' })).not.toBeInTheDocument();
  });

  // An approver needs the way to the refunds that wait for them.
  it('AppLayout_GivenAnApprover_ShouldShowTheApprovalsLink', async () => {
    // Arrange
    server.use(http.get('/api/refunds/me', () => HttpResponse.json(bob)));

    // Act
    renderAt('/refunds');

    // Assert
    expect(await screen.findByRole('link', { name: 'Approvals' })).toHaveAttribute(
      'href',
      '/approvals',
    );
  });

  // The sign-out must end the session at the identity provider too, through the BFF logout URL.
  it('AppLayout_WhenTheUserSignsOut_ShouldGoToTheLogoutUrlOfTheSession', async () => {
    // Arrange
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    const { user } = renderAt('/');

    // Act
    await user.click(await screen.findByRole('button', { name: 'Alice Smith' }));
    expect(screen.getByText('AliceSmith@example.com')).toBeInTheDocument();
    await user.click(screen.getByRole('menuitem', { name: 'Sign out' }));

    // Assert
    expect(assign).toHaveBeenCalledWith('/bff/logout?sid=session-1');
  });

  // A visitor sees the public page with a way to sign in, and no personal navigation.
  it('AppLayout_GivenAVisitor_ShouldOfferTheSignIn', async () => {
    // Arrange
    server.use(http.get('/bff/user', () => new HttpResponse(null, { status: 401 })));
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    const { user } = renderAt('/');

    // Act
    const navigation = screen.getByRole('navigation', { name: 'Main' });
    await user.click(await within(navigation).findByRole('button', { name: 'Sign in' }));

    // Assert
    expect(screen.queryByRole('link', { name: 'My refunds' })).not.toBeInTheDocument();
    expect(assign).toHaveBeenCalledWith('/bff/login?returnUrl=%2Frefunds');
  });

  // Opening a private page without a session goes to the sign-in and comes back to that page.
  it('AppLayout_GivenAVisitorOnAPrivatePage_ShouldSendThemToTheSignIn', async () => {
    // Arrange
    server.use(http.get('/bff/user', () => new HttpResponse(null, { status: 401 })));
    const assign = vi.spyOn(browser, 'assign').mockImplementation(() => undefined);
    const path = `/refunds/${waitingRefund.runId}`;

    // Act
    renderAt(path);

    // Assert
    await waitFor(() => {
      expect(assign).toHaveBeenCalledWith(`/bff/login?returnUrl=${encodeURIComponent(path)}`);
    });
  });
});

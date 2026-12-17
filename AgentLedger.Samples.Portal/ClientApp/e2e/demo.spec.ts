import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

// The walkthrough of the portal: Alice files three refunds, Bob approves the big one and settles
// the one whose payment is unknown, and Alice sees both completed. The demo users sign in at the
// identity provider with the credentials of the environment, so none are kept in the repository.

interface DemoUser {
  username: string;
  password: string;
}

function demoUser(name: 'ALICE' | 'BOB'): DemoUser {
  const username = process.env[`DEMO_USER_${name}`];
  const password = process.env[`DEMO_PASSWORD_${name}`];
  if (!username || !password) {
    throw new Error(`Set DEMO_USER_${name} and DEMO_PASSWORD_${name} to run the walkthrough.`);
  }

  return { username, password };
}

async function signIn(page: Page, user: DemoUser): Promise<void> {
  await page.goto('/');
  await page.getByRole('button', { name: 'Sign in' }).first().click();

  // The login page belongs to the identity provider, so it is found by its labels only.
  await page.getByLabel(/username/i).fill(user.username);
  await page.getByLabel(/password/i).fill(user.password);
  await page.getByRole('button', { name: /login/i }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'My refunds' })).toBeVisible();
}

// The details page has a back link with the same name, so the app bar is searched only.
function navLink(page: Page, name: string) {
  return page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name, exact: true });
}

async function fileRefund(page: Page, example: RegExp): Promise<string> {
  await navLink(page, 'My refunds').click();
  await page.getByRole('button', { name: example }).click();
  await page.getByRole('button', { name: 'Send request' }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'Refund request' })).toBeVisible();
  const runId = new URL(page.url()).pathname.split('/').pop();
  if (!runId) {
    throw new Error(`No run id in ${page.url()}.`);
  }

  return runId;
}

const paymentsUrl = process.env.PAYMENTS_URL ?? 'http://localhost:8081';

// What Bob does at the payment provider: he looks the charge up by the key the portal shows him. The
// payment API of the demo refuses the lookups of this order for a minute after the charge.
async function findCharge(request: APIRequestContext, idempotencyKey: string): Promise<string> {
  let chargeId = '';
  await expect
    .poll(
      async () => {
        const response = await request.get(`${paymentsUrl}/charges`, {
          params: { idempotencyKey },
        });
        if (response.ok()) {
          const charges = (await response.json()) as { chargeId: string }[];
          chargeId = charges[0]?.chargeId ?? '';
        }

        return chargeId;
      },
      { timeout: 90_000 },
    )
    .not.toBe('');

  return chargeId;
}

function runStatus(page: Page, label: string) {
  return page.getByRole('status').filter({ hasText: label });
}

test('Alice files three refunds, Bob approves one and settles one, Alice sees them completed', async ({
  page,
  browser,
  request,
}, testInfo) => {
  // Alice files order-1001, which is refunded at once.
  await signIn(page, demoUser('ALICE'));
  await fileRefund(page, /order-1001/);
  await expect(runStatus(page, 'Completed')).toBeVisible({ timeout: 60_000 });
  await expect(page.getByText('Below the approval threshold.')).toBeVisible();

  // Alice files order-1003, which waits for an approver.
  const bigRefund = await fileRefund(page, /order-1003/);
  await expect(runStatus(page, 'Waiting for approval')).toBeVisible({ timeout: 60_000 });

  // Alice files order-1004, whose payment gets no answer and cannot be checked either.
  const unknownRefund = await fileRefund(page, /order-1004/);
  await expect(runStatus(page, 'Outcome unknown')).toBeVisible({ timeout: 60_000 });

  // Bob signs in in a browser of his own and approves the big one.
  const bobContext = await browser.newContext({
    baseURL: testInfo.project.use.baseURL,
    viewport: testInfo.project.use.viewport,
    recordVideo: { dir: testInfo.outputPath('bob') },
  });
  const bobPage = await bobContext.newPage();
  await signIn(bobPage, demoUser('BOB'));
  await navLink(bobPage, 'Approvals').click();
  const card = bobPage
    .getByRole('article')
    .filter({ has: bobPage.locator(`a[href="/refunds/${bigRefund}"]`) });
  await card.getByRole('textbox', { name: 'Comment (optional)' }).fill('The jacket came back.');
  await card.getByRole('button', { name: 'Approve' }).click();
  await expect(bobPage.getByText('The refund was approved.')).toBeVisible();

  // Bob looks the lost charge up at the payment API and settles the payment with it.
  const unknownCard = bobPage
    .getByRole('article')
    .filter({ has: bobPage.locator(`a[href="/refunds/${unknownRefund}"]`) });
  const chargeId = await findCharge(request, `${unknownRefund}:pay-refund`);
  await unknownCard.getByRole('radio', { name: 'I found the charge' }).check();
  await unknownCard.getByRole('textbox', { name: 'Charge id' }).fill(chargeId);
  await unknownCard.getByRole('button', { name: 'Settle payment' }).click();
  await expect(bobPage.getByText(/^The payment was settled\./)).toBeVisible();
  await bobContext.close();

  // Alice's details page asks every 30 seconds while the payment is unknown, so it turns completed
  // by itself, with the charge Bob found.
  await expect(runStatus(page, 'Completed')).toBeVisible({ timeout: 90_000 });
  await expect(page.getByText(chargeId)).toBeVisible();

  // The approved refund completed as well.
  await page.goto(`/refunds/${bigRefund}`);
  await expect(runStatus(page, 'Completed')).toBeVisible({ timeout: 60_000 });
  await expect(page.getByText(/Approved by/)).toBeVisible();
});

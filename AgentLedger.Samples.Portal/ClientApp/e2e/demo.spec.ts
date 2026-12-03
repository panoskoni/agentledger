import { expect, test, type Page } from '@playwright/test';

// The walkthrough of the portal: Alice files two refunds, Bob approves the big one, and Alice sees
// it completed. The demo users sign in at the identity provider with the credentials of the
// environment, so none are kept in the repository.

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

function runStatus(page: Page, label: string) {
  return page.getByRole('status').filter({ hasText: label });
}

test('Alice files two refunds, Bob approves the big one, Alice sees it completed', async ({
  page,
  browser,
}, testInfo) => {
  // Alice files order-1001, which is refunded at once.
  await signIn(page, demoUser('ALICE'));
  await fileRefund(page, /order-1001/);
  await expect(runStatus(page, 'Completed')).toBeVisible({ timeout: 60_000 });
  await expect(page.getByText('Below the approval threshold.')).toBeVisible();

  // Alice files order-1003, which waits for an approver.
  const bigRefund = await fileRefund(page, /order-1003/);
  await expect(runStatus(page, 'Waiting for approval')).toBeVisible({ timeout: 60_000 });

  // Bob signs in in a browser of his own and approves it.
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
  await bobContext.close();

  // Alice's details page polls while the refund waits, so it turns completed by itself.
  await expect(runStatus(page, 'Completed')).toBeVisible({ timeout: 60_000 });
  await expect(page.getByText(/Approved by/)).toBeVisible();
});

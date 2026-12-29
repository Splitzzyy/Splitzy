import { AxeBuilder } from '@axe-core/playwright';
import { test as base, expect, Page } from '@playwright/test';
import { randomInt, randomUUID } from 'node:crypto';
import { DATABASE, sql } from './database';

export { expect };

export const PASSWORD = randomUUID(); // only for the accounts of this run

export interface Person { name: string; email: string; page: Page }

/** What the sign-in pages load from elsewhere. It gets no answer here; every other host fails the test. */
const LEFT_OUT = ['accounts.google.com'];

export const test = base.extend<{
  /** A new browser session. Nothing it does leaves this computer. */
  visit: () => Promise<Page>;
  /** Someone with a verified account, logged in, in a session of their own. */
  person: (name: string) => Promise<Person>;
}>({
  visit: async ({ browser, baseURL }, use) => {
    const contexts: Awaited<ReturnType<typeof browser.newContext>>[] = [];
    const problems: string[] = [];
    await use(async () => {
      // An address of its own for everyone: the API allows five sign-ins a minute from one
      const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': newAddress() } });
      contexts.push(context);
      await context.route(url => url.origin !== new URL(baseURL!).origin, route => {
        const { host } = new URL(route.request().url());
        if (!LEFT_OUT.includes(host)) problems.push(`Request to ${host}`);
        return route.abort();
      });
      const page = await context.newPage();
      page.on('console', message => {
        if (/content.security.policy/i.test(message.text())) problems.push(`In ${page.url()}: ${message.text()}`);
      });
      page.on('pageerror', error => problems.push(`Error in ${page.url()}: ${error.message}`));
      return page;
    });
    await Promise.all(contexts.map(context => context.close()));
    expect(problems).toEqual([]);
  },
  page: async ({ visit }, use) => use(await visit()),
  person: async ({ visit, baseURL }, use) => use(async name => {
    const email = newEmail(name);
    const from = newAddress();
    const post = async (path: string, body: object) => {
      const answer = await fetch(baseURL + path, {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Forwarded-For': from }, body: JSON.stringify(body)
      });
      if (!answer.ok) throw new Error(`${path}: ${answer.status} ${await answer.text()}`);
    };
    await post('/api/Auth/signup', { name, email, password: PASSWORD });
    await post('/api/Auth/verify-email', { token: await verificationToken(email) });
    const page = await visit();
    await page.goto('/login');
    await logIn(page, email);
    return { name, email, page };
  })
});

const newAddress = () => [10, randomInt(256), randomInt(256), randomInt(256)].join('.');

export const newEmail = (name: string) => `${name.toLowerCase()}.${randomUUID().slice(0, 8)}@example.com`;

/** What the email would hold */
export async function verificationToken(email: string): Promise<string> {
  const [row] = await sql(DATABASE, 'SELECT v.token FROM email_verifications v JOIN users u USING (user_id) WHERE u.email = $1 AND NOT v.is_used', [email]);
  return row.token;
}

/** On the login page */
export async function logIn(page: Page, email: string): Promise<void> {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Welcome back' })).toBeHidden();
}

/** No serious or critical finding of axe, light and dark, in what is on the screen now. Only in Chromium: the page is the same in the others. */
export async function expectAccessible(page: Page): Promise<void> {
  if (page.context().browser()!.browserType().name() !== 'chromium') return;
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme });
    await expect(page.locator('html')).toHaveAttribute('data-theme', colorScheme);
    await page.evaluate(() => Promise.all(document.getAnimations() // colors fade; what blinks forever is not waited for
      .filter(animation => animation.effect?.getComputedTiming().endTime !== Infinity).map(animation => animation.finished.catch(() => { }))));
    const { violations } = await new AxeBuilder({ page }).analyze();
    const found = violations.filter(({ impact }) => impact === 'serious' || impact === 'critical')
      .map(({ id, nodes }) => ({ id, elements: nodes.map(node => `${node.target}: ${node.failureSummary}`) }));
    expect.soft(found, `${colorScheme}, ${page.url()}`).toEqual([]);
  }
  await page.emulateMedia({ colorScheme: null });
}

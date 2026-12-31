import { createGroup } from './app';
import { expect, expectAccessible, logIn, newEmail, PASSWORD, test, verificationToken } from './fixtures';

test('sign up, verify, log in and create a group with two people', async ({ page }) => {
  const email = newEmail('anna');
  await page.goto('/');
  await expect(page).toHaveURL(/\/welcome$/);
  await expectAccessible(page);
  await page.getByRole('link', { name: 'Sign up' }).click();

  await expect(page.getByRole('heading', { name: 'Create your account' })).toBeVisible();
  await expectAccessible(page);
  await page.getByLabel('Name').fill('Anna Rao');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(PASSWORD);
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();
  await expect(page.getByText(`We sent a link to ${email}.`)).toBeVisible();
  await expectAccessible(page);

  await test.step('logging in is refused before the email is verified', async () => {
    await page.getByRole('link', { name: 'Log in' }).click();
    await expect(page.getByRole('heading', { name: 'Welcome back' })).toBeVisible();
    await page.getByLabel('Email').fill(email);
    await page.getByLabel('Password', { exact: true }).fill(PASSWORD);
    await page.getByRole('button', { name: 'Log in' }).click();
    await expect(page.getByRole('alert')).toContainText('Please verify your email before logging in');
    await expectAccessible(page);
  });

  await page.goto(`/verify-email?token=${await verificationToken(email)}`);
  await expect(page.getByRole('heading', { name: 'Your email is verified' })).toBeVisible();
  await page.getByRole('link', { name: 'Log in' }).click();
  await logIn(page, email);
  await expect(page).toHaveURL(/\/dashboard$/);
  await expect(page.getByRole('heading', { name: 'Start with a group' })).toBeVisible();
  await expectAccessible(page);

  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Groups' }).click();
  await expect(page.getByRole('heading', { name: 'Start with a group' })).toBeVisible();
  await expectAccessible(page);
  await page.getByRole('main').getByRole('button', { name: 'Create a group' }).click();
  const form = page.getByRole('dialog', { name: 'New group' });
  await form.getByLabel('Group name').fill('Goa trip');
  for (const someone of ['ben', 'cara']) {
    await form.getByLabel('Add people by email').fill(newEmail(someone));
    await form.getByRole('button', { name: 'Add', exact: true }).click();
  }
  await expect(form.getByText('2 people added')).toBeVisible();
  await expectAccessible(page);
  await form.getByRole('button', { name: 'Create group' }).click();

  await expect(page.getByRole('heading', { name: 'Goa trip', level: 1 })).toBeVisible();
  await expect(page.getByText('3 members', { exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Ready for the first expense' })).toBeVisible();
  await expectAccessible(page);
});

test('after logging out and in as someone else nothing of the first person is left', async ({ person }) => {
  const [anna, ben] = await Promise.all([person('Annalena'), person('Benedikt')]);
  await createGroup(anna.page, 'Secret surprise', []);
  const page = anna.page;
  await page.goto('/profile');
  await expect(page.getByRole('region', { name: 'Email' })).toContainText(anna.email);
  await expectAccessible(page);
  const annasId = await page.evaluate(() => localStorage.getItem('userId'));

  await page.getByRole('button', { name: 'Log out' }).click();
  await expect(page).toHaveURL(/\/welcome$/);
  expect(await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }))).not.toMatch(new RegExp(`${anna.email}|Annalena|token|"${annasId}"`));
  expect(await page.context().cookies()).toEqual([]);
  await page.goBack();
  await expect(page.getByText('Annalena')).toHaveCount(0);

  await page.goto('/login');
  await logIn(page, ben.email);
  for (const [path, title] of [['/dashboard', /./], ['/all-groups', 'Groups'], ['/recent-activity', /activity/i], ['/profile', 'Benedikt']] as const) {
    await test.step(path, async () => {
      const loaded = page.waitForResponse(answer => answer.url().includes('/api/Dashboard/dashboard') && answer.ok());
      await page.goto(path);
      await loaded;
      await expect(page.getByRole('main').getByRole('heading', { name: title }).first()).toBeVisible();
      await expect(page.locator('body')).not.toContainText(/Annalena|Secret surprise/);
    });
  }
  await expect(page.getByRole('region', { name: 'Email' })).toContainText(ben.email);
});

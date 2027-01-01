import { Locator } from '@playwright/test';
import { expect, expectAccessible, test } from './fixtures';

for (const [path, heading] of [
  ['/welcome', /^More memories/],
  ['/forgot-password', /password/i],
  ['/setup-password?token=e2e', /password/i],
  ['/verify-email', 'Verify your email'],
  ['/verify-email?token=e2e', 'Verify your email'],
  ['/join/broken', "Can't open this invite"],
  ['/terms', 'Terms'],
  ['/privacy', 'Privacy']
] as const) {
  test(`${path} is accessible`, async ({ page }) => {
    await page.goto(path);
    await expect(page.getByRole('heading', { name: heading, level: 1 })).toBeVisible();
    await expectAccessible(page);
  });
}

test('the terms and the privacy page open from everywhere, and lead back', async ({ page, person }) => {
  await page.goto('/register');
  await page.getByLabel('Name').fill('Anna');
  const [tab] = await Promise.all([page.context().waitForEvent('page'), page.getByRole('link', { name: 'privacy page' }).click()]);
  await expect(tab.getByRole('heading', { name: 'Privacy', level: 1 })).toBeVisible();
  await expect(page.getByLabel('Name')).toHaveValue('Anna');
  await tab.close();

  await page.goto('/welcome');
  await page.getByRole('link', { name: 'Terms' }).click();
  await expect(page.getByRole('heading', { name: 'Terms', level: 1 })).toBeInViewport(); // the link is at the end of its page
  await page.getByRole('link', { name: 'privacy page' }).click();
  await expect(page.getByRole('heading', { name: 'Privacy', level: 1 })).toBeInViewport();
  await page.reload();
  const landing = page.getByRole('link', { name: 'Create a free account' }).first();
  for (const before of [page.getByRole('heading', { name: 'Terms', level: 1 }), landing]) {
    await page.getByRole('button', { name: 'Back' }).click();
    await expect(before).toBeVisible();
  }

  // Not from inside the app: to its start, not to the page before
  await page.goto('/login');
  await page.goto('/privacy');
  await page.getByRole('button', { name: 'Back' }).click();
  await expect(landing).toBeVisible();

  const { page: signedIn } = await person('Anna');
  await signedIn.goto('/profile');
  await signedIn.getByRole('link', { name: 'Privacy' }).click();
  await expect(signedIn.getByRole('heading', { name: 'Privacy', level: 1 })).toBeInViewport();
  await signedIn.getByRole('button', { name: 'Back' }).click();
  await expect(signedIn.getByRole('button', { name: 'Log out' })).toBeVisible();
});

test('the forms on the profile are accessible', async ({ person, hasTouch }) => {
  const { page } = await person('Anna');
  await page.goto('/profile');
  await page.getByRole('button', { name: 'Change name' }).click();
  await expect(page.getByRole('textbox', { name: 'Name' })).toBeFocused();
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByLabel('Current password')).toBeFocused();
  await expectAccessible(page);
  await press(page.getByRole('button', { name: 'Delete my account' }), hasTouch);
  await expect(page.getByRole('dialog', { name: 'Delete your account?' })).toBeVisible();
  await expectAccessible(page);
});

for (const [path, role, name, then] of [
  ['/login', 'button', 'Show password', 'Hide password'],
  ['/login', 'link', 'Create an account', 'Create your account'],
  ['/register', 'link', 'Log in', 'Welcome back']
] as const) {
  test(`${path}: a press on "${name}" arrives when it leaves a wrong field`, async ({ page, hasTouch }) => {
    for (const value of ['', 'anna']) {
      await page.goto(path);
      await page.getByLabel('Email').fill(value);
      await expect(page.getByLabel('Email')).toBeFocused();
      await press(page.getByRole(role, { name }), hasTouch);
      await expect(page.getByRole(role === 'link' ? 'heading' : 'button', { name: then })).toBeVisible();
      if (role === 'button') await expect(page.getByLabel('Email')).toHaveAccessibleDescription(/^Enter /);
    }
  });
}

/** A press like a person's, longer than a frame, at the upper edge: if the page moves meanwhile, it misses. */
async function press(target: Locator, touch: boolean): Promise<void> {
  if (touch) return target.tap({ position: { x: 20, y: 3 } });
  await target.scrollIntoViewIfNeeded();
  const before = (await target.boundingBox())!;
  const { mouse } = target.page();
  await mouse.move(before.x + 20, before.y + 3);
  await mouse.down();
  await target.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
  expect.soft(await target.boundingBox()).toEqual(before);
  await mouse.up();
}

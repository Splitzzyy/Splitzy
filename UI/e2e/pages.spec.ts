import { Locator } from '@playwright/test';
import { expect, expectAccessible, test } from './fixtures';

for (const [path, heading] of [
  ['/forgot-password', /password/i],
  ['/setup-password?token=e2e', /password/i],
  ['/verify-email', 'Verify your email'],
  ['/verify-email?token=e2e', 'Verify your email'],
  ['/join/broken', "Can't open this invite"]
] as const) {
  test(`${path} is accessible`, async ({ page }) => {
    await page.goto(path);
    await expect(page.getByRole('heading', { name: heading, level: 1 })).toBeVisible();
    await expectAccessible(page);
  });
}

test('the forms on the profile are accessible', async ({ person, hasTouch }) => {
  const { page } = await person('Anna');
  await page.goto('/profile');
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

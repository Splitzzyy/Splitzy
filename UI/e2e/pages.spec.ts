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

test('the forms on the profile are accessible', async ({ person }) => {
  const { page } = await person('Anna');
  await page.goto('/profile');
  await page.getByRole('button', { name: 'Delete my account' }).click();
  const question = page.getByRole('dialog', { name: 'Delete your account?' });
  await expect(question).toBeVisible();
  await expectAccessible(page);
  await question.getByRole('button', { name: 'Keep my account' }).click();
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByLabel('Current password')).toBeVisible();
  await expectAccessible(page);
});

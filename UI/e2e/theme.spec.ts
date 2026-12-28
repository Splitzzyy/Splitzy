import { expect, test } from './fixtures';

test('the theme follows the device until someone chooses one, which is there before the app starts', async ({ person }) => {
  const { page } = await person('Anna');
  const look = () => page.evaluate(() => {
    const style = getComputedStyle(document.documentElement);
    return `${style.colorScheme} ${style.getPropertyValue('--bg').trim().toUpperCase()}`;
  });
  const [light, dark] = ['light #F7FAF8', 'dark #0B1415'];

  await page.goto('/profile');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect.poll(look).toBe(dark);
  await page.emulateMedia({ colorScheme: 'light' });
  await expect.poll(look).toBe(light);

  await page.getByRole('group', { name: 'Theme' }).getByRole('button', { name: 'Dark' }).click();
  await expect.poll(look).toBe(dark);
  await page.getByRole('button', { name: 'Log out' }).click();
  await expect(page).toHaveURL(/\/welcome$/);

  // Neither the app nor its style sheet arrives: only what the page itself holds
  await page.route(/\.(js|css)$/, route => route.abort());
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  expect(await look()).toBe(dark);
});

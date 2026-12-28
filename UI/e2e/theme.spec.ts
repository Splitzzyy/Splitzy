import { Page } from '@playwright/test';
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

// Google's button is an iframe with a transparent page. Browsers paint white behind it when its color-scheme differs from what is around it.
test("nothing light is around Google's button on a dark page", async ({ page }) => {
  await page.route('https://accounts.google.com/gsi/client', route => route.fulfill({
    contentType: 'text/javascript',
    body: `google = { accounts: { id: { initialize() { }, renderButton(parent) {
      parent.innerHTML = '<iframe title="Google" srcdoc="<body></body>" style="display:block;width:100%;height:44px"></iframe>';
    } } } }`
  }));
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.goto('/login');
  const frame = page.getByTitle('Google');
  await expect(frame).toBeVisible();
  await expect.poll(async () => colorInTheMiddle(page, await frame.screenshot())).toBe('11,20,21'); // --bg: #0B1415
});

const colorInTheMiddle = (page: Page, png: Buffer) => page.evaluate(async data => {
  const image = new Image();
  image.src = `data:image/png;base64,${data}`;
  await image.decode();
  const canvas = document.createElement('canvas').getContext('2d')!;
  canvas.drawImage(image, -image.width / 2, -image.height / 2);
  return [...canvas.getImageData(0, 0, 1, 1).data].slice(0, 3).join();
}, png.toString('base64'));

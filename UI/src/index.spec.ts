// @ts-expect-error: a text, read by the test build only
import html from './index.html' with { loader: 'text' };
// @ts-expect-error: a text, read by the test build only
import manifest from '../public/manifest.webmanifest' with { loader: 'text' };
// @ts-expect-error: a text, read by the test build only
import nginx from '../nginx.conf' with { loader: 'text' };
// @ts-expect-error: a text, read by the test build only
import logo from '../public/logo.svg' with { loader: 'text' };
// @ts-expect-error: bytes, read by the test build only
import icon from '../public/icons/icon-192x192.png' with { loader: 'binary' };
// @ts-expect-error: bytes, read by the test build only
import maskable from '../public/icons/maskable-192x192.png' with { loader: 'binary' };
// @ts-expect-error: bytes, read by the test build only
import preview from '../public/preview.png' with { loader: 'binary' };
import { environment } from './environments/environment';

describe('index.html', () => {
  let page: Document;
  beforeEach(() => (page = new DOMParser().parseFromString(html, 'text/html')));

  const structuredData = (from: Document) => JSON.parse(from.querySelector('script[type="application/ld+json"]')!.textContent!);

  it('claims no rating, and calls the app Splitzy everywhere', () => {
    expect(html).not.toContain('aggregateRating');
    expect(html.match(/splitz(?!y)/gi)).toBeNull();
    expect(page.title).toContain('Splitzy');
    expect(structuredData(page).name).toBe('Splitzy');
  });

  it('says that scanning is in the Android app', () => {
    const about = [...page.querySelectorAll('meta[content]')].map(meta => meta.getAttribute('content')!)
      .concat(structuredData(page).description).filter(text => /scan|receipt/i.test(text));
    expect(about.length).toBe(3);
    about.forEach(text => expect(text).toMatch(/scan[^.]*Android/i));
  });

  it('fills in the address of the site', () => {
    const script = [...page.scripts].find(s => s.text.includes('siteUrl'))!;
    // `document` and `location` are those of the page here
    new Function('document', 'location', script.text)(page, { origin: 'https://example.com' });
    expect(page.querySelector('meta[property="og:url"]')!.getAttribute('content')).toBe('https://example.com/');
    expect(page.querySelector('meta[name="twitter:url"]')!.getAttribute('content')).toBe('https://example.com/');
    expect(structuredData(page).url).toBe('https://example.com/');
  });

  for (const [saved, device, shown] of [
    [null, 'light', 'light'], [null, 'dark', 'dark'], ['purple', 'light', 'light'], ['purple', 'dark', 'dark'],
    ['light', 'dark', 'light'], ['light', 'light', 'light'], ['dark', 'light', 'dark'], ['dark', 'dark', 'dark']
  ]) {
    it(`has the right colors before the app starts: ${saved ?? 'nothing'} saved, ${device} device`, () => {
      const script = [...page.head.querySelectorAll('script')].find(s => s.text.includes('data-theme'))!;
      new Function('document', 'localStorage', 'matchMedia', script.text)(page, { getItem: (key: string) => key === 'theme' ? saved : null },
        (query: string) => ({ matches: query === `(prefers-color-scheme: ${device})` }));
      expect(page.documentElement.dataset['theme']).toBe(shown!);
      expect(page.documentElement.style.colorScheme).toBe(shown!);
      expect(page.querySelector<HTMLMetaElement>('meta[name="theme-color"]')!.content).toBe(shown === 'dark' ? '#0B1415' : '#007A55');
    });
  }

  it('follows the device when the browser blocks the storage', () => {
    const script = [...page.head.querySelectorAll('script')].find(s => s.text.includes('data-theme'))!;
    new Function('document', 'localStorage', 'matchMedia', script.text)(page, { getItem: () => { throw new Error('blocked'); } }, () => ({ matches: true }));
    expect(page.documentElement.dataset['theme']).toBe('dark');
  });

  it('keeps the font, small icons and the manifest', () => {
    const links = [...page.querySelectorAll('link')].map(link => `${link.rel} ${link.getAttribute('href')}`);
    expect(links).toEqual(jasmine.arrayContaining(['preload /fonts/inter.woff2', 'icon icons/icon-96x96.png', 'apple-touch-icon icons/maskable-192x192.png', 'manifest manifest.webmanifest']));
  });

  it('shows the page without waiting for another site', () => {
    expect([...page.querySelectorAll('link[rel=stylesheet]')].map(link => link.getAttribute('href'))).toEqual([]);
    expect([...page.querySelectorAll('script[src]')].map(script => script.getAttribute('src'))).toEqual([]);
  });

  it('lets the browser run only the scripts of the page', async () => {
    const policy: string = nginx.match(/add_header Content-Security-Policy "([^"]+)" always;/)?.[1] ?? '';
    const allowed = policy.match(/script-src ([^;]+)/)?.[1].split(' ') ?? [];
    // What the build adds to load the styles later, and the scripts in the page. A changed script needs its new hash in nginx.conf
    const inPage = [...page.scripts].filter(script => !script.src && !script.type).map(script => script.text);
    const hashes = await Promise.all(["this.media='all'", ...inPage].map(sha256));
    expect(inPage.length).toBe(2);
    expect(allowed).toEqual(jasmine.arrayWithExactContents(["'self'", "'unsafe-hashes'", ...hashes, 'https://accounts.google.com/gsi/client']));
    expect(policy).toContain("default-src 'self'");
    expect(policy).toContain("img-src 'self' data:"); // the logo on Google's button
    expect(nginx).toContain('add_header Strict-Transport-Security "max-age=31536000" always;');
  });

  it('uses the API of the address it is opened at, so a developer never works on the live site', () => {
    expect(environment.apiBaseUrl).toBe('');
  });

  it('shows our own preview picture for shared links, with the full address filled in by nginx', async () => {
    const tags = ['meta[property="og:image"]', 'meta[name="twitter:image"]'].map(tag => page.querySelector(tag)!.outerHTML);
    for (const tag of tags) expect(tag).toContain('content="/preview.png"');
    expect(html).not.toContain('i.ibb.co');
    expect(nginx).toContain(`sub_filter 'content="/preview.png"' 'content="\${SITE_URL}/preview.png"';`);
    const { width, height } = await pixels(preview);
    const declared = ['width', 'height'].map(side => Number(page.querySelector(`meta[property="og:image:${side}"]`)!.getAttribute('content')));
    expect([width, height]).toEqual([1200, 630]);
    expect(declared).toEqual([1200, 630]);
  });

  it('has round icons, and full squares for places that cut out their own shape', async () => {
    const icons: { src: string, sizes: string, purpose: string }[] = JSON.parse(manifest).icons;
    expect(icons.filter(({ purpose }) => purpose === 'any').length).toBe(8);
    expect(icons.filter(({ purpose }) => purpose === 'maskable').map(({ src }) => src))
      .toEqual(['icons/maskable-192x192.png', 'icons/maskable-512x512.png']);
    expect(icons.every(({ src, sizes, purpose }) => ['any', 'maskable'].includes(purpose) && src.includes(sizes))).toBeTrue();

    const green = [8, 127, 70, 255]; // #087F46, the same all over
    expect(logo).toContain('fill="#087F46"');
    expect(logo).not.toContain('Gradient');
    const [round, square] = [await pixels(icon), await pixels(maskable)];
    expect(round.at(0, 0)[3]).toBe(0);
    for (const [x, y] of [[96, 8], [96, 184]]) expect(round.at(x, y)).toEqual(green);
    for (const [x, y] of [[0, 0], [191, 0], [0, 191], [191, 191]]) expect(square.at(x, y)).toEqual(green);
  });
});

/** As browsers do it: with the line ends of a parsed page */
async function sha256(script: string) {
  const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(script.replace(/\r\n/g, '\n')));
  return `'sha256-${btoa(String.fromCharCode(...new Uint8Array(hash)))}'`;
}

async function pixels(png: Uint8Array) {
  const picture = await createImageBitmap(new Blob([new Uint8Array(png)], { type: 'image/png' }));
  const { width, height } = picture;
  const canvas = new OffscreenCanvas(width, height).getContext('2d')!;
  canvas.drawImage(picture, 0, 0);
  return { width, height, at: (x: number, y: number) => [...canvas.getImageData(x, y, 1, 1).data] };
}

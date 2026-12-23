// @ts-expect-error: a text, read by the test build only
import html from './index.html' with { loader: 'text' };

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

  it('says nothing about scanning', () => {
    expect(html).not.toMatch(/\bscan|receipt/i);
  });

  it('fills in the address of the site', () => {
    const script = [...page.scripts].find(s => s.text.includes('siteUrl'))!;
    // `document` and `location` are those of the page here
    new Function('document', 'location', script.text)(page, { origin: 'https://example.com' });
    expect(page.querySelector('meta[property="og:url"]')!.getAttribute('content')).toBe('https://example.com/');
    expect(page.querySelector('meta[name="twitter:url"]')!.getAttribute('content')).toBe('https://example.com/');
    expect(structuredData(page).url).toBe('https://example.com/');
  });

  it('keeps the font, the icons and the manifest', () => {
    const links = [...page.querySelectorAll('link')].map(link => `${link.rel} ${link.getAttribute('href')}`);
    expect(links).toEqual(jasmine.arrayContaining(['preload /fonts/inter.woff2', 'icon ./splitzy.png', 'apple-touch-icon ./splitzy.png', 'manifest manifest.webmanifest']));
  });

  it('shows the page without waiting for another site', () => {
    const blocking = [...page.querySelectorAll<HTMLLinkElement>('link[rel=stylesheet]:not([media=print])')].map(link => link.getAttribute('href'));
    expect(blocking).toEqual([]);
    expect([...page.querySelectorAll('script[src]')].map(script => script.getAttribute('src'))).toEqual([]);
  });
});

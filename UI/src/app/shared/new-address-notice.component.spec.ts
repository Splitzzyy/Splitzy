import { TestBed } from '@angular/core/testing';
import { renderAtWidth } from '../testing/render-at-width';
import { NewAddressNoticeComponent, newAddress } from './new-address-notice.component';

describe('New address notice', () => {
  for (const [from, to] of [
    ['https://splitzy.aarshiv.in/', 'https://splitzy.bytego.app/'],
    ['https://splitzy.aarshiv.in/join/abc?x=1#y', 'https://splitzy.bytego.app/join/abc?x=1#y'],
    ['https://splitzy.bytego.app/login', null],
    ['http://localhost:4200/', null],
    ['https://splitzy.aarshiv.in.example.com/', null],
  ] as const) {
    it(`${from} moves to ${to}`, () => expect(newAddress(new URL(from))).toBe(to));
  }

  function open(url: string | null) {
    const fixture = TestBed.createComponent(NewAddressNoticeComponent);
    const get = spyOnProperty(fixture.componentInstance, 'url').and.returnValue(url);
    fixture.detectChanges();
    return { fixture, get, element: fixture.nativeElement as HTMLElement };
  }

  it('says nothing on any other address', () => {
    expect(TestBed.createComponent(NewAddressNoticeComponent).componentInstance.url).toBeNull();
    expect(open(null).element.textContent!.trim()).toBe('');
  });

  it('links to the page that is open, and can be closed', () => {
    const { fixture, get, element } = open('https://splitzy.bytego.app/');
    get.and.returnValue('https://splitzy.bytego.app/join/abc');
    fixture.detectChanges();
    const link = element.querySelector('a')!;
    expect(link.href).toBe('https://splitzy.bytego.app/join/abc');

    element.querySelector<HTMLButtonElement>('button[aria-label="Close"]')!.click();
    fixture.detectChanges();
    expect(element.textContent!.trim()).toBe('');
  });

  it('moves the page down instead of covering it, and stays next to the sidebar', () => {
    const page = document.createElement('div');
    page.innerHTML = '<nav class="sidebar"></nav><main>Page</main>';
    page.prepend(open('https://splitzy.bytego.app/').element);
    document.body.append(page);
    for (const [width, left] of [[320, 0], [1023, 0], [1024, 260]]) {
      const copy = renderAtWidth(page, width);
      const [bar, main] = ['.notice', 'main'].map(name => copy.querySelector(name)!.getBoundingClientRect());
      expect(bar.left).withContext(`${width}`).toBe(copy.body.getBoundingClientRect().left + left);
      expect(main.top).withContext(`${width}`).toBeGreaterThanOrEqual(bar.bottom);
      expect(copy.documentElement.scrollWidth).withContext(`${width}`).toBeLessThanOrEqual(width);
      copy.defaultView!.frameElement!.remove();
    }
    page.remove();
  });
});

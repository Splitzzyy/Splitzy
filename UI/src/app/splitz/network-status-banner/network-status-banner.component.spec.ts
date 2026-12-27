import { ComponentFixture, TestBed, fakeAsync, tick } from '@angular/core/testing';

import { renderAtWidth } from '../../testing/render-at-width';
import { NetworkStatusBannerComponent } from './network-status-banner.component';

describe('NetworkStatusBannerComponent', () => {
  let component: NetworkStatusBannerComponent;
  let fixture: ComponentFixture<NetworkStatusBannerComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [NetworkStatusBannerComponent]
    })
    .compileComponents();

    fixture = TestBed.createComponent(NetworkStatusBannerComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('says that nothing can be saved offline, and promises no sync', () => {
    window.dispatchEvent(new Event('offline'));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('You are offline. Changes can\'t be saved until you reconnect.');

    window.dispatchEvent(new Event('online'));
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Back online.');
    expect(fixture.nativeElement.textContent).not.toContain('ync');
  });

  describe('when the connection changes', () => {
    const text = () => fixture.nativeElement.textContent.trim();
    const goes = (event: 'online' | 'offline') => {
      window.dispatchEvent(new Event(event));
      fixture.detectChanges();
    };
    const wait = (ms: number) => {
      tick(ms);
      fixture.detectChanges();
    };

    it('says nothing while nothing happened', () => expect(text()).toBe(''));

    it('shows the last state, also after quick changes', fakeAsync(() => {
      goes('offline');
      goes('online');
      wait(2000);
      goes('offline');
      wait(10000); // the "Back online" of before does not hide it
      expect(text()).toContain('You are offline.');
      goes('online');
      goes('offline');
      goes('online');
      expect(text()).toBe('Back online.');
      wait(2999);
      expect(text()).toBe('Back online.');
      wait(1);
      expect(text()).toBe('');
    }));
  });

  it('says so when the page is opened offline', () => {
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    const opened = TestBed.createComponent(NetworkStatusBannerComponent);
    opened.detectChanges();
    expect(opened.nativeElement.querySelector('[role=status]').textContent).toContain('You are offline.');
  });

  it('moves the page down instead of covering it, and stays next to the sidebar', () => {
    window.dispatchEvent(new Event('offline'));
    fixture.detectChanges();
    const page = document.createElement('div');
    page.innerHTML = '<nav class="sidebar"></nav><main>Page</main>';
    page.prepend(fixture.nativeElement);
    document.body.append(page);
    for (const [width, left] of [[360, 0], [1023, 0], [1024, 260]]) {
      const copy = renderAtWidth(page, width);
      const [bar, main] = ['.banner', 'main'].map(name => copy.querySelector(name)!.getBoundingClientRect());
      expect(bar.left).withContext(`${width}`).toBe(copy.body.getBoundingClientRect().left + left);
      expect(main.top).withContext(`${width}`).toBeGreaterThanOrEqual(bar.bottom);
      copy.defaultView!.frameElement!.remove();
    }
    page.remove();
  });
});

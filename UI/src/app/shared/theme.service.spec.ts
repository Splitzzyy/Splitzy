import { TestBed } from '@angular/core/testing';
import { ThemeService } from './theme.service';

describe('ThemeService', () => {
  const root = document.documentElement;
  let device: EventTarget & { matches: boolean };

  beforeEach(() => {
    localStorage.clear();
    device = Object.assign(new EventTarget(), { matches: false });
    spyOn(window, 'matchMedia').withArgs('(prefers-color-scheme: dark)').and.returnValue(device as unknown as MediaQueryList);
  });
  afterEach(() => {
    localStorage.clear();
    root.removeAttribute('data-theme');
    root.style.colorScheme = '';
  });

  const start = () => {
    const theme = TestBed.inject(ThemeService);
    TestBed.tick();
    return theme;
  };
  const setDevice = (dark: boolean) => {
    device.matches = dark;
    device.dispatchEvent(Object.assign(new Event('change'), { matches: dark }));
    TestBed.tick();
  };
  const shown = () => {
    expect(root.style.colorScheme).withContext('scroll bars and fields').toBe(root.dataset['theme']!);
    return root.dataset['theme'];
  };

  for (const saved of [null, '', 'purple']) {
    it(`follows the device, also when it changes, with ${saved === null ? 'no choice' : `"${saved}"`} saved`, () => {
      if (saved !== null) localStorage.setItem('theme', saved);
      expect(start().choice()).toBe('device');
      expect(shown()).toBe('light');
      setDevice(true);
      expect(shown()).toBe('dark');
      setDevice(false);
      expect(shown()).toBe('light');
    });
  }

  for (const choice of ['light', 'dark'] as const) {
    it(`keeps ${choice}, whatever the device does, also after loading the page again`, () => {
      start().choose(choice);
      TestBed.tick();
      for (const dark of [true, false]) {
        setDevice(dark);
        expect(shown()).toBe(choice);
      }
      expect(localStorage.getItem('theme')).toBe(choice);

      TestBed.resetTestingModule();
      root.removeAttribute('data-theme');
      expect(start().choice()).toBe(choice);
      expect(shown()).toBe(choice);
    });
  }

  it('saves nothing for the device, and follows it again', () => {
    device.matches = true;
    const theme = start();
    theme.choose('light');
    theme.choose('device');
    TestBed.tick();
    expect(shown()).toBe('dark');
    expect(localStorage.getItem('theme')).toBeNull();
  });

  it('follows a choice made in another tab', () => {
    const theme = start();
    localStorage.setItem('theme', 'dark');
    window.dispatchEvent(new StorageEvent('storage', { key: 'theme' }));
    TestBed.tick();
    expect(theme.choice()).toBe('dark');
    expect(shown()).toBe('dark');
  });

  it('ignores what other tabs save for something else, and follows them when everything is cleared', () => {
    const theme = start();
    theme.choose('dark');
    localStorage.removeItem('theme');
    window.dispatchEvent(new StorageEvent('storage', { key: 'token' }));
    expect(theme.choice()).toBe('dark');
    window.dispatchEvent(new StorageEvent('storage', { key: null }));
    expect(theme.choice()).toBe('device');
  });

  it('works when the browser blocks the storage: the device, and a choice for this visit', () => {
    const blocked = () => { throw new DOMException('blocked', 'SecurityError'); };
    for (const method of ['getItem', 'setItem', 'removeItem'] as const) spyOn(Storage.prototype, method).and.callFake(blocked);
    device.matches = true;
    const theme = start();
    expect(shown()).toBe('dark');
    for (const [choice, expected] of [['light', 'light'], ['device', 'dark']] as const) {
      theme.choose(choice);
      TestBed.tick();
      expect(shown()).toBe(expected);
      expect(theme.choice()).toBe(choice);
    }
  });

  it('colors the bar of the browser', () => {
    const meta = document.head.appendChild(Object.assign(document.createElement('meta'), { name: 'theme-color' }));
    const theme = start();
    const light = meta.content;
    theme.choose('dark');
    TestBed.tick();
    expect([light, meta.content]).toEqual(['#007A55', '#0B1415']);
    meta.remove();
  });
});

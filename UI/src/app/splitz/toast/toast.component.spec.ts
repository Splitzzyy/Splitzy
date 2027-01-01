import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed, fakeAsync, tick } from '@angular/core/testing';

import { renderAtWidth } from '../../testing/render-at-width';
import { SplitzService } from '../services/splitz.service';
import { ToastComponent } from './toast.component';

describe('ToastComponent', () => {
  let component: ToastComponent;
  let fixture: ComponentFixture<ToastComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ToastComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(ToastComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  describe('messages', () => {
    const page = () => fixture.nativeElement as HTMLElement;
    const toasts = () => [...page().querySelectorAll('.toast')].map(toast => toast.querySelector('.toast-text')!.textContent!.trim());
    const button = (label: string) => [...page().querySelectorAll('button')].find(b => (b.ariaLabel ?? b.textContent!.trim()) === label)!;
    let undone: number;

    const show = (message: string, withUndo = false) => {
      const service = TestBed.inject(SplitzService);
      if (withUndo) service.show(message, 'success', undefined, { label: 'Undo', run: () => undone++ });
      else service.show(message);
      fixture.detectChanges();
    };
    const wait = (ms: number) => {
      tick(ms);
      fixture.detectChanges();
    };

    /** element.focus() or blur(). While the browser page itself has no focus, that changes activeElement without an event: then it is sent here. */
    const change = (element: HTMLElement, how: 'focus' | 'blur') => {
      const type = how === 'focus' ? 'focusin' : 'focusout';
      let sent = false;
      element.addEventListener(type, () => sent = true, { once: true });
      element[how]();
      if (!sent) element.dispatchEvent(new FocusEvent(type, { bubbles: true }));
    };

    beforeEach(() => undone = 0);

    it('are announced, each one on its own', () => {
      const region = page().querySelector('[role=status]')!; // there before the first message
      expect(region.getAttribute('aria-atomic')).toBe('false');
      show('Expense added');
      expect(region.textContent).toContain('Expense added');
      expect(page().querySelector('button')).toBeNull();
    });

    it('leave after 2.5 seconds, or after 8 with an action; one does not remove the other', fakeAsync(() => {
      show('Payment recorded', true);
      show('Expense added');
      expect(toasts()).toEqual(['Payment recorded', 'Expense added']);
      wait(2500);
      expect(toasts()).toEqual(['Payment recorded']);
      wait(5499);
      expect(toasts()).toEqual(['Payment recorded']);
      wait(1);
      expect(toasts()).toEqual([]);
      expect(undone).toBe(0);
    }));

    it('that say something failed stay for 5 seconds', fakeAsync(() => {
      TestBed.inject(SplitzService).show('Could not save', 'error');
      fixture.detectChanges();
      wait(4999);
      expect(toasts()).toEqual(['Could not save']);
      wait(1);
      expect(toasts()).toEqual([]);
    }));

    it('run their action once and leave', fakeAsync(() => {
      show('Payment recorded', true);
      const undo = button('Undo');
      undo.click();
      undo.click();
      fixture.detectChanges();
      expect(undone).toBe(1);
      expect(toasts()).toEqual([]);
      wait(8000);
      expect(undone).toBe(1);
    }));

    it('can be dismissed without running the action', fakeAsync(() => {
      show('Payment recorded', true);
      button('Dismiss').click();
      wait(8000);
      expect(toasts()).toEqual([]);
      expect(undone).toBe(0);
    }));

    it('stay while focused, also when the pointer leaves, and get their full time afterwards', fakeAsync(() => {
      show('Payment recorded', true);
      wait(7000);
      change(button('Undo'), 'focus');
      wait(20000);
      change(button('Dismiss'), 'focus');
      page().querySelector('.toast')!.dispatchEvent(new MouseEvent('mouseleave'));
      wait(20000);
      expect(toasts()).toEqual(['Payment recorded']);
      change(button('Dismiss'), 'blur');
      wait(7999);
      expect(toasts()).toEqual(['Payment recorded']);
      wait(1);
      expect(toasts()).toEqual([]);
    }));

    it('stay while the pointer is on them', fakeAsync(() => {
      show('Payment recorded', true);
      page().querySelector('.toast')!.dispatchEvent(new MouseEvent('mouseenter'));
      wait(20000);
      expect(toasts()).toEqual(['Payment recorded']);
      page().querySelector('.toast')!.dispatchEvent(new MouseEvent('mouseleave'));
      wait(8000);
      expect(toasts()).toEqual([]);
    }));

    it('with an action come next in the tab order, after what has the focus', fakeAsync(() => {
      const opener = document.createElement('button');
      document.body.prepend(opener);
      opener.focus();
      const container = page().querySelector('.toast-container') as HTMLElement;
      const raise = spyOn(container, 'showPopover').and.callThrough();
      show('Expense added');
      wait(0);
      expect(raise).not.toHaveBeenCalled();
      show('Payment recorded', true);
      wait(0);
      opener.remove();
      expect(raise.calls.allArgs() as any[]).toEqual([[{ source: opener }]]);
      expect(container.matches(':popover-open')).toBeTrue();
      wait(8000);
    }));

    for (const [width, room] of [[360, 77], [1023, 77], [1024, 0]]) {
      it(`leave ${room} px for the bottom bar at ${width} px`, () => {
        show('Payment recorded', true);
        page().querySelector('.toast-container')!.removeAttribute('popover'); // not open in the copy
        const copy = renderAtWidth(page(), width);
        try {
          expect(copy.defaultView!.innerHeight - copy.querySelector('.toast')!.getBoundingClientRect().bottom).toBe(room + 16);
        } finally {
          copy.defaultView!.frameElement!.remove();
        }
      });
    }

    it('keep a long text away from the edges', () => {
      show('Venkatanarasimharajuvaripeta paid you ₹99,99,999.00'.repeat(2), true);
      page().querySelector('.toast-container')!.removeAttribute('popover'); // not open in the copy
      const copy = renderAtWidth(page(), 320);
      try {
        const [toast, text] = ['.toast', '.toast-text'].map(selector => copy.querySelector(selector)!.getBoundingClientRect());
        const range = copy.createRange();
        range.selectNodeContents(copy.querySelector('.toast-text')!);
        expect(text.height).withContext('several lines').toBeGreaterThan(60);
        expect(range.getBoundingClientRect().top - toast.top).toBeGreaterThanOrEqual(8);
      } finally {
        copy.defaultView!.frameElement!.remove();
      }
    });

    it('leave the buttons at the bottom of an open dialog free', fakeAsync(() => {
      const container = page().querySelector('.toast-container') as HTMLElement;
      const dialog = document.createElement('dialog');
      document.body.append(dialog);
      dialog.showModal();
      show('Payment recorded', true);
      expect(container.getBoundingClientRect().top).toBe(88);
      dialog.remove();
      expect(innerHeight - container.getBoundingClientRect().bottom).toBeLessThan(100);
      wait(8000);
    }));

    it('come above an open dialog, which would cover them', () => {
      const container = page().querySelector('.toast-container') as HTMLElement;
      const raise = spyOn(container, 'showPopover').and.callThrough();
      show('One');
      expect(raise).not.toHaveBeenCalled();
      const dialog = document.createElement('dialog');
      document.body.append(dialog);
      dialog.showModal();
      show('Two');
      expect(raise).toHaveBeenCalledTimes(1);
      const service = TestBed.inject(SplitzService);
      service.dismiss(service['toasts$'].value[0].id);
      expect(raise).withContext('one leaves').toHaveBeenCalledTimes(1);
      dialog.remove();
      expect(container.matches(':popover-open')).toBeTrue();
    });
  });
});

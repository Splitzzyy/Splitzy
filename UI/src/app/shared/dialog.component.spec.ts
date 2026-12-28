import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, inject } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { renderAtWidth } from '../testing/render-at-width';
import { until } from '../testing/http-testing';
import { expectSavedOnce } from '../testing/save-once';
import { IdempotencyKeys } from '../splitz/utils/idempotency.util';
import { DialogComponent } from './dialog.component';

@Component({
  imports: [DialogComponent],
  template: `
    <button id="opener" (click)="open = true">Open</button>
    @if (open) {
      <app-dialog #dialog title="Settle up" [busy]="busy" maxWidth="460px" (closed)="open = false; closed = closed + 1" [small]="small" [steady]="steady">
        <form id="pay" (submit)="$event.preventDefault(); submitted = submitted + 1">
          <input id="amount" autofocus>
          <div [style.height.px]="height"></div>
        </form>
        @if (footer) {
          <div footer>
            <button id="cancel" type="button" (click)="dialog.close()">Cancel</button>
            <button id="save" form="pay" [disabled]="busy">Save</button>
          </div>
        }
      </app-dialog>
    }`
})
class Host {
  open = false;
  busy = false;
  footer = true;
  small = false;
  steady = false;
  closed = 0;
  submitted = 0;
  height = 10;
}

/** A form as the screens build it */
@Component({
  selector: 'app-saving',
  imports: [DialogComponent],
  template: `
    @if (open) {
      <app-dialog title="Add" [busy]="busy" (closed)="open = false">
        <form id="add" (submit)="$event.preventDefault(); save()"></form>
        <button footer form="add" [disabled]="busy" [attr.aria-busy]="busy">{{ busy ? 'Saving' : 'Save' }}</button>
      </app-dialog>
    }`
})
class Saving {
  open = true;
  busy = false;
  name = 'a';
  private readonly keys = new IdempotencyKeys();
  private readonly http = inject(HttpClient);

  save() {
    this.busy = true;
    const { idempotencyKey, ...body } = this.keys.addTo({ name: this.name });
    this.http.post('/save', body, { headers: { 'Idempotency-Key': idempotencyKey } })
      .subscribe({ next: () => this.open = false, error: () => this.busy = false });
  }
}

@Component({ imports: [Saving], template: '<app-saving />' })
class SavingPage { }

it('a form in an app-dialog passes expectSavedOnce', () => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const page = TestBed.createComponent(SavingPage);
  page.detectChanges();
  const form = page.debugElement.children[0].componentInstance as Saving;
  expectSavedOnce(page, TestBed.inject(HttpTestingController), 'app-saving', '/save', 'Save', () => form.name = 'b');
});

describe('app-dialog', () => {
  let fixture: ComponentFixture<Host>;
  let host: Host;
  const find = <T extends HTMLElement>(selector: string) => fixture.nativeElement.querySelector(selector) as T;
  const dialog = () => find<HTMLDialogElement>('dialog');
  const refresh = () => {
    fixture.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  const set = (values: Partial<Host>) => {
    Object.assign(host, values);
    refresh();
  };

  beforeEach(() => {
    fixture = TestBed.createComponent(Host);
    host = fixture.componentInstance;
    fixture.detectChanges();
    find('#opener').focus();
    find('#opener').click();
    refresh();
  });

  it('opens as a modal, named by its title, with the focus on the field marked for it', () => {
    expect(dialog().matches(':modal')).toBeTrue(); // the browser keeps Tab inside
    expect(document.getElementById(dialog().getAttribute('aria-labelledby')!)!.textContent).toBe('Settle up');
    expect(document.activeElement).toBe(find('#amount'));
  });

  it('closes with its button and gives the focus back to what opened it', async () => {
    find('[aria-label=Close]').click();
    await until(() => host.closed === 1);
    refresh();
    expect(dialog()).toBeNull();
    expect(document.activeElement).toBe(find('#opener'));
  });

  it('gives the focus back when the page takes it away, as after saving', () => {
    set({ open: false });
    expect(document.activeElement).toBe(find('#opener'));
    expect(host.closed).toBe(0);
  });

  it('closes on Escape', () => {
    expect(dialog().getAttribute('closedby')).toBe('any');
    expect(dialog().dispatchEvent(new Event('cancel', { cancelable: true }))).toBeTrue();
  });

  it('does not close while busy: not with Escape, its button or close()', async () => {
    set({ busy: true });
    expect(dialog().getAttribute('closedby')).toBe('none');
    expect(dialog().dispatchEvent(new Event('cancel', { cancelable: true }))).toBeFalse();
    expect(find<HTMLButtonElement>('[aria-label=Close]').disabled).toBeTrue();
    find('#cancel').click();
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(dialog().open).toBeTrue();
    expect(host.closed).toBe(0);
  });

  for (const clicked of [false, true]) {
    it(`gives the focus back to the button that was disabled while busy${clicked ? ', also after a click on an empty spot' : ''}`, async () => {
      find('#save').focus();
      set({ busy: true });
      find('#save').blur(); // what the browser does to a disabled button, a moment later
      if (clicked) {
        dialog().tabIndex = -1; // focus() needs it, a click doesn't
        dialog().focus();
        expect(document.activeElement).toBe(dialog());
      }
      set({ busy: false });
      await until(() => document.activeElement === find('#save'));
    });
  }

  it('a button in the footer submits the form in the body', () => {
    find('#save').click();
    expect(host.submitted).toBe(1);
  });

  it('has no footer when none is given', () => {
    expect(find('footer').offsetHeight).toBeGreaterThan(0);
    set({ footer: false });
    expect(find('footer').offsetHeight).toBe(0);
  });

  it('scrolls the body and keeps title and footer in place, full screen below 1024px and as a card above', () => {
    set({ height: 3000 });
    for (const [width, card] of [[360, false], [1023, false], [1024, true]] as const) {
      const page = renderAtWidth(dialog(), width);
      const copy = page.querySelector('dialog')!;
      copy.close();
      copy.showModal();
      const box = copy.getBoundingClientRect();
      expect([box.width, box.height]).withContext(`${width}px`).toEqual(card ? [460, 860] : [page.documentElement.clientWidth, 900]);
      expect(copy.querySelector('footer')!.getBoundingClientRect().bottom).withContext(`${width}px`).toBeCloseTo(box.bottom, 0);
      expect(page.documentElement.scrollWidth).withContext(`${width}px`).toBeLessThanOrEqual(width);
      page.defaultView!.frameElement!.remove();
    }
  });

  it('steady: content that comes later scrolls, and the buttons stay where they are', () => {
    const at = (width: number) => {
      const page = renderAtWidth(dialog(), width);
      const copy = page.querySelector('dialog')!;
      copy.close();
      copy.showModal();
      const [box, button] = [copy, copy.querySelector('#save')!].map(element => element.getBoundingClientRect());
      page.defaultView!.frameElement!.remove();
      return { height: box.height, button: button.top };
    };
    set({ steady: true });
    const before = at(1024);
    set({ height: 3000 });
    expect(at(1024)).toEqual(before);
    expect(at(360).height).withContext('full screen, as always').toBe(900);
    set({ steady: false });
    expect(at(1024).height).withContext('follows its content again').toBe(860);
  });

  it('small: a box in the middle at every width, without a close button', () => {
    set({ small: true });
    expect(find('[aria-label=Close]')).toBeNull();
    for (const width of [360, 1366]) {
      const page = renderAtWidth(dialog(), width);
      const copy = page.querySelector('dialog')!;
      copy.close();
      copy.showModal();
      const box = copy.getBoundingClientRect();
      expect(box.width).withContext(`${width}px`).toBe(Math.min(420, page.documentElement.clientWidth - 32));
      expect(box.left + box.width / 2).withContext(`${width}px`).toBeCloseTo(page.documentElement.clientWidth / 2, 0);
      expect(box.top + box.height / 2).withContext(`${width}px`).toBeCloseTo(450, 0);
      page.defaultView!.frameElement!.remove();
    }
  });
});

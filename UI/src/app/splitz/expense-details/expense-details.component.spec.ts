import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';

import { environment } from '../../../environments/environment';
import { until } from '../../testing/http-testing';
import { renderAtWidth } from '../../testing/render-at-width';
import { expectSavedOnce } from '../../testing/save-once';
import { ExpenseModalComponent } from '../dashboard/expense-modal/expense-modal.component';
import { SplitzService } from '../services/splitz.service';
import { ExpenseDetailsComponent } from './expense-details.component';
import { ExpenseDetailsStore } from './expense-details.store';

const url = (endpoint: string) => environment.apiBaseUrl + endpoint;
const EXPENSE = url(environment.endpoints.GET_EXPENSE_DETAILS);
const DELETE = url(environment.endpoints.DELETE_EXPENSE) + '/23';
const UPDATE = url(environment.endpoints.UPDATE_EXPENSE);
const GROUP = url(environment.endpoints.GROUP) + '/1';

const person = (userId: number, userName: string | null, amount: number) => ({ userId, userName, amount });
const DINNER = {
  expenseId: 23, name: 'Dinner at the shack', amount: 3860, category: 1, paidBy: { userId: 9, userName: 'Meera' }, payments: [person(9, 'Meera', 3860)],
  splits: [person(7, 'Ann', 965), person(8, 'Kabir', 965), person(9, 'Meera', 965), person(10, 'Dev', 965)],
  groupId: 1, groupName: 'Goa trip', createdAt: '2026-12-12T18:40:00', addedBy: { userId: 8, userName: 'Kabir' }
};
const MEMBERS = DINNER.splits.map(({ userId, userName }) => ({ memberId: userId, memberName: userName }));

describe('ExpenseDetailsStore', () => {
  let http: HttpTestingController;
  let store: ExpenseDetailsStore;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), ExpenseDetailsStore] });
    http = TestBed.inject(HttpTestingController);
    store = TestBed.inject(ExpenseDetailsStore);
  });
  afterEach(() => http.verify());
  const missing = { status: 404, statusText: 'x' };

  for (const deleted of [false, true]) {
    const [first, second] = deleted ? ['/deleted', ''] : ['', '/deleted'];
    it(`asks for a${deleted ? ' deleted one' : 'n expense'} first when it should be one, and for the other after a 404`, () => {
      const got = jasmine.createSpy();
      store.get(23, deleted).subscribe(got);
      http.expectOne(`${EXPENSE}/23${first}`).flush('', missing);
      http.expectOne(`${EXPENSE}/23${second}`).flush({ data: DINNER });
      expect(got).toHaveBeenCalledOnceWith(DINNER);
    });
  }

  it('asks once when the answer is no 404', () => {
    const failed = jasmine.createSpy();
    store.get(23, true).subscribe({ error: failed });
    http.expectOne(`${EXPENSE}/23/deleted`).flush('', { status: 500, statusText: 'x' });
    expect(failed).toHaveBeenCalledTimes(1);
  });
});

describe('ExpenseDetailsComponent', () => {
  let fixture: ComponentFixture<ExpenseDetailsComponent>;
  let http: HttpTestingController;
  let page: HTMLElement;
  let deleted: jasmine.Spy;
  let shown: jasmine.Spy;

  beforeEach(() => {
    localStorage.setItem('userId', '7');
    spyOn(Date, 'now').and.returnValue(Date.parse('2026-12-23T08:30:00Z'));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), ExpenseDetailsStore] });
    http = TestBed.inject(HttpTestingController);
    shown = spyOn(TestBed.inject(SplitzService), 'show');
    fixture = TestBed.createComponent(ExpenseDetailsComponent);
    page = fixture.nativeElement;
    deleted = jasmine.createSpy();
    fixture.componentInstance.deleted.subscribe(deleted);
    fixture.componentRef.setInput('expenseId', 23);
    fixture.componentRef.setInput('panel', true);
    fixture.detectChanges();
  });
  afterEach(() => {
    http.match(({ url }) => url.endsWith('/history')); // of every expense shown, has a spec of its own
    http.verify();
    localStorage.clear();
  });

  const refresh = async () => {
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const answer = async (more: object = {}, id = 23) => {
    http.expectOne(`${EXPENSE}/${id}`).flush({ success: true, data: { ...DINNER, expenseId: id, ...more } });
    await refresh();
  };
  const text = (element: Element | null = page) => element?.textContent!.replace(/\s+/g, ' ').trim() ?? '';
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => (b.ariaLabel ?? text(b)) === label)!;
  const click = async (label: string) => {
    button(label).click();
    await refresh();
  };
  const facts = () => Object.fromEntries([...page.querySelectorAll('dl > div')].map(line => [text(line.querySelector('dt')), text(line.querySelector('dd'))]));
  const list = (title: string) => {
    const section = [...page.querySelectorAll('section section')].find(s => text(s.querySelector('h3')) === title);
    return [...section!.querySelectorAll('li')].map(li => [...li.querySelectorAll('span')].map(text).join(' '));
  };
  const form = () => fixture.debugElement.query(By.directive(ExpenseModalComponent))?.componentInstance as ExpenseModalComponent | undefined;
  /** The form asks the API for the expense, and once per page load whether it takes several payers. */
  const openForm = async () => {
    await click('Edit expense');
    http.expectOne(GROUP).flush({ groupId: 1, name: 'Goa trip', members: MEMBERS });
    await until(() => (fixture.detectChanges(), !!form()), 3000);
    http.expectOne(`${EXPENSE}/capabilities`).flush({ multiplePayers: true });
    await answer();
  };

  it('is not held up by its history, or hidden when that fails', async () => {
    await answer();
    expect(text()).toContain('Your share₹965.00');
    expect(button('Edit expense')).toBeDefined();
    button('History').click();
    http.expectOne(`${EXPENSE}/23/history`).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text()).toContain("Couldn't load the history");
    expect(text()).toContain('Your share₹965.00');
    expect(button('Edit expense')).toBeDefined();
  });

  it('shows its history, also after a change', async () => {
    await answer();
    const added = { id: 1, type: 'added', user: { userId: 8, userName: 'Kabir' }, createdAt: null, name: 'Dinner', amount: 5, details: null, changes: null };
    button('History').click();
    http.expectOne(`${EXPENSE}/23/history`).flush({ events: [added], more: false });
    fixture.detectChanges();
    expect(text(page.querySelector('app-expense-history'))).toContain('Kabir added this');
    TestBed.inject(SplitzService).renameGroup(1, { groupName: 'Trip', idempotencyKey: 'a' }).subscribe(); // any change
    http.expectOne({ method: 'PUT' }).flush({});
    await answer({ amount: 9 });
    http.expectOne(`${EXPENSE}/23/history`).flush({ events: [{ ...added, id: 2, type: 'updated' }, added], more: false });
    fixture.detectChanges();
    expect(text(page.querySelector('app-expense-history'))).toContain('Kabir edited this');
  });

  describe('content', () => {
    it('shows everything about the expense', async () => {
      expect(text()).toContain('Loading expense');
      await answer();
      expect(text(page.querySelector('h3'))).toBe('Dinner at the shack');
      expect(text(page.querySelector('app-receipt'))).toMatch(/^Dinner at the shack₹3,860.00Sun 13 Dec 2026/);
      expect(text()).toContain('Your share₹965.00');
      expect(facts()).toEqual({ Group: 'Goa trip', Category: 'Food', 'Added by': 'Kabir' });
      expect(page.querySelector('dl a')!.getAttribute('href')).toBe('/group/7/1');
      expect(list('Paid by')).toEqual(['Meera ₹3,860.00']);
      expect(list('Split equally, 4 people')).toEqual(['You ₹965.00', 'Kabir ₹965.00', 'Meera ₹965.00', 'Dev ₹965.00']);
    });

    it('lists several payers, shares by amount and what the person lent', async () => {
      await answer({ payments: [person(7, 'Ann', 3000), person(9, 'Meera', 860)], splits: [person(7, 'Ann', 100.1), person(9, 'Meera', 3759.9)], addedBy: { userId: 7, userName: 'Ann' } });
      expect(text()).toContain('You lent₹2,899.90');
      expect(list('Paid by')).toEqual(['You ₹3,000.00', 'Meera ₹860.00']);
      expect(list('Split by amount')).toEqual(['You ₹100.10', 'Meera ₹3,759.90']);
      expect(facts()['Added by']).toBe('You');
    });

    it('calls shares equal that differ by a paisa, and one person a person', async () => {
      await answer({ splits: [person(7, 'Ann', 33.34), person(8, 'Kabir', 33.33), person(9, 'Meera', 33.33)] });
      expect(list('Split equally, 3 people').length).toBe(3);
      fixture.componentRef.setInput('expenseId', 24);
      await refresh();
      await answer({ splits: [person(7, 'Ann', 100)], payments: [person(7, 'Ann', 100)] }, 24);
      expect(list('Split equally, 1 person')).toEqual(['You ₹100.00']);
      expect(text()).toContain('Your share₹100.00');
    });

    it('says when the person is not part of it, leaves out who added it when unknown, and names deleted people', async () => {
      await answer({ splits: [person(8, 'Deleted user', 1930), person(9, null, 1930)], addedBy: null });
      expect(text()).toContain("You're not part of this expense");
      expect(facts()['Added by']).toBeUndefined();
      expect(list('Split equally, 2 people')).toEqual(['Deleted user ₹1,930.00', 'Someone ₹1,930.00']);
    });

    it('shows the date it counts for and the note, as text', async () => {
      await answer({ expenseDate: '2025-12-31', note: 'Table 4\n<img src=x> & ' + 'x'.repeat(200) });
      expect(text(page.querySelector('app-receipt'))).toContain('Wed 31 Dec 2025');
      const note = [...page.querySelectorAll('section')].find(s => s.querySelector('h3')?.textContent === 'Note')!.querySelector('p')!;
      expect(note.textContent).toBe('Table 4\n<img src=x> & ' + 'x'.repeat(200));
      expect(note.querySelector('img')).toBeNull();
      expect(getComputedStyle(note).whiteSpace).toBe('pre-wrap');
      expect(note.scrollWidth).withContext('long words are wrapped').toBeLessThanOrEqual(note.clientWidth);
    });

    it('has no heading for a missing note', async () => {
      await answer({ note: null });
      expect([...page.querySelectorAll('h3')].map(h => h.textContent)).not.toContain('Note');
    });

    it('works with an older API: no group, date, who added it or payers', async () => {
      const older = { payments: undefined, groupId: undefined, groupName: undefined, createdAt: undefined, addedBy: undefined };
      await answer(older);
      expect(facts()).toEqual({ Category: 'Food' });
      expect(list('Paid by')).toEqual(['Meera ₹3,860.00']);
      expect(text()).not.toMatch(/undefined|null|NaN/);
      expect(button('Edit expense')).toBeUndefined();
      expect(text()).toContain('To edit this expense, open it from its group.');
      expect(button('Delete')).toBeDefined();

      fixture.componentRef.setInput('group', { groupId: 1, groupName: 'Goa trip' });
      await refresh();
      expect(facts()).toEqual({ Group: 'Goa trip', Category: 'Food' });
      await click('Edit expense');
      http.expectOne(GROUP);
    });

    for (const status of [403, 404]) {
      it(`explains ${status}, without buttons to change it`, async () => {
        http.expectOne(`${EXPENSE}/23`).flush(null, { status, statusText: 'x' });
        if (status === 404) http.expectOne(`${EXPENSE}/23/deleted`).flush('', { status, statusText: 'x' });
        await refresh();
        expect(text(page.querySelector('[role=alert]'))).toBe("This expense was deleted, or you're not in its group.");
        expect([...page.querySelectorAll('button')].map(b => b.ariaLabel)).toEqual(['Close']);
      });
    }

    it('can try again', async () => {
      http.expectOne(`${EXPENSE}/23`).error(new ProgressEvent('error'));
      await refresh();
      expect(text(page.querySelector('[role=alert]'))).toBe("Couldn't load this expense");
      await click('Try again');
      expect(text()).toContain('Loading expense');
      await answer();
      expect(text()).toContain('Dinner at the shack');
    });

    it('cancels its request when it is closed, and after signing out', async () => {
      const first = http.expectOne(`${EXPENSE}/23`);
      TestBed.inject(SplitzService).setUserId(8);
      expect(first.cancelled).toBeTrue();
      const other = TestBed.createComponent(ExpenseDetailsComponent);
      other.componentRef.setInput('expenseId', 24);
      other.detectChanges();
      const second = http.expectOne(`${EXPENSE}/24`);
      other.destroy();
      expect(second.cancelled).toBeTrue();
    });

    it('is a dialog unless the page has a panel for it', async () => {
      await answer();
      expect(page.querySelector('dialog')).toBeNull();
      fixture.componentRef.setInput('panel', false);
      await refresh();
      expect(page.querySelector('dialog')!.open).toBeTrue();
      expect([...page.querySelectorAll('dialog footer button')].map(b => text(b))).toEqual(['Delete', 'Edit expense']);
      expect(text(page.querySelector('dialog'))).toContain('Your share₹965.00');
    });
  });

  describe('tabs', () => {
    const added = { id: 1, type: 'added', user: { userId: 8, userName: 'Kabir' }, createdAt: null, name: 'Dinner', amount: 5, details: null, changes: null };
    const openDialog = async () => {
      fixture.componentRef.setInput('panel', false);
      await answer();
    };
    /** What a person sees at this width */
    const seenAt = (width: number) => {
      const copy = renderAtWidth(page.querySelector('dialog')!, width);
      const dialog = copy.querySelector('dialog')!;
      dialog.style.removeProperty('--dialog-height'); // of this window
      dialog.close();
      dialog.showModal();
      const seen = (selector: string) => [...copy.querySelectorAll(selector)].some(e => e.checkVisibility({ visibilityProperty: true }));
      const result = { tabs: seen('[aria-label=Details]'), receipt: seen('app-receipt'), people: seen('dialog section:not(app-receipt *) ul'), list: seen('app-receipt section:nth-of-type(2) ul'), heading: seen('app-expense-history h3'), history: seen('ol'), height: dialog.offsetHeight };
      copy.defaultView!.frameElement!.remove();
      return result;
    };
    const pressed = () => [...page.querySelectorAll('[aria-label=Details] button')].map(tab => tab.getAttribute('aria-pressed'));

    it('on a computer show the receipt or the history, in a window of the same height', async () => {
      await openDialog();
      expect(pressed()).toEqual(['true', 'false']);
      const receipt = seenAt(1366);
      expect(receipt).toEqual(jasmine.objectContaining({ tabs: true, receipt: true, heading: false, history: false }));

      await click('History');
      await click('History'); // a second click changes nothing
      http.expectOne(`${EXPENSE}/23/history`).flush({ events: [added], more: false });
      await refresh();
      expect(pressed()).toEqual(['false', 'true']);
      expect(seenAt(1024)).toEqual({ ...seenAt(1366), height: jasmine.any(Number) as any });
      expect(seenAt(1366)).toEqual({ tabs: true, receipt: false, people: false, list: false, heading: false, history: true, height: receipt.height });

      await click('Receipt');
      expect(seenAt(1366)).toEqual(receipt);
      await click('History');
      http.expectNone(`${EXPENSE}/23/history`);
    });

    it('a long history scrolls instead of making the window taller', async () => {
      await openDialog();
      const dialog = page.querySelector('dialog')!;
      await click('History');
      await refresh();
      const height = dialog.style.getPropertyValue('--dialog-height');
      expect(height).toMatch(/^\d/);
      http.expectOne(`${EXPENSE}/23/history`).flush({ events: Array.from({ length: 20 }, (_, i) => ({ ...added, id: 20 - i })), more: false });
      await refresh();
      expect(dialog.style.getPropertyValue('--dialog-height')).toBe(height);
      await click('Receipt');
      await refresh();
      expect(dialog.style.getPropertyValue('--dialog-height')).toBe('');
    });

    describe('with more than 5 people', () => {
      const crowd = (amounts: number[]) => ({ splits: amounts.map((amount, i) => person(i + 7, 'P' + i, amount)) });
      const openCrowd = async (amounts: number[]) => {
        fixture.componentRef.setInput('panel', false);
        await answer(crowd(amounts));
      };
      const line = () => [...page.querySelectorAll<HTMLElement>('app-receipt button')].find(b => text(b).includes('Show all'));

      it('have one for the people, and the receipt only a line that opens it', async () => {
        await openCrowd(Array(20).fill(193));
        expect([...page.querySelectorAll('[data-tab]')].map(text)).toEqual(['Receipt', 'People', 'History']);
        const receipt = seenAt(1366);
        expect(receipt).toEqual(jasmine.objectContaining({ receipt: true, list: false, people: false }));
        expect(text(line())).toMatch(/\+16\s*Show all 20 people\s*₹193\.00 each/);

        const focus = spyOn(page.querySelector<HTMLElement>('[data-tab=People]')!, 'focus'); // this window may be too narrow for the tabs
        line()!.click();
        await refresh();
        expect(pressed()).toEqual(['false', 'true', 'false']);
        expect(focus).toHaveBeenCalled();
        expect(seenAt(1366)).toEqual({ ...receipt, receipt: false, people: true });
        expect(page.querySelectorAll('dialog section:not(app-receipt *) li').length).toBe(20);

        await click('History');
        http.expectOne(`${EXPENSE}/23/history`).flush({ events: [added], more: false });
        await refresh();
        expect(seenAt(1366)).toEqual({ ...receipt, receipt: false, history: true });
        await click('People');
        expect(seenAt(1366)).toEqual({ ...receipt, receipt: false, people: true });
      });

      it('the receipt is as high with 50 people as with 6', async () => {
        await openCrowd(Array(6).fill(10));
        const height = () => {
          const copy = renderAtWidth(page.querySelector('dialog')!, 1366);
          const dialog = copy.querySelector('dialog')!;
          dialog.close();
          dialog.showModal();
          const result = copy.querySelector<HTMLElement>('app-receipt')!.offsetHeight;
          copy.defaultView!.frameElement!.remove();
          return result;
        };
        const before = height();
        fixture.componentInstance.expense.update(expense => ({ ...expense!, ...crowd(Array(50).fill(10)) }));
        await refresh();
        expect(height()).toBe(before);
      });

      it('the line says what each pays only when that is the same', async () => {
        await openCrowd([1, 2, 3, 4, 5, 6]);
        expect(text(line())).toMatch(/Show all 6 people\s*6 people$/);
      });

      it('the line says "about" when shares differ by a paisa', async () => {
        await openCrowd([16.67, 16.67, 16.67, 16.67, 16.66, 16.66]);
        expect(text(line())).toContain('about ₹16.67 each');
      });

      it('phones keep the list in the receipt', async () => {
        await openCrowd(Array(6).fill(10));
        line()!.click(); // the window was wide at first
        await refresh();
        expect(seenAt(412)).toEqual(jasmine.objectContaining({ tabs: false, receipt: true, list: true, people: false }));
      });
    });

    it('an expense without shares still opens', async () => {
      fixture.componentRef.setInput('panel', false);
      await answer({ splits: [] });
      expect([...page.querySelectorAll('[data-tab]')].map(text)).toEqual(['Receipt', 'History']);
      expect(page.querySelector('app-receipt')).not.toBeNull();
    });

    it('have none for 5 people', async () => {
      fixture.componentRef.setInput('panel', false);
      await answer({ splits: Array.from({ length: 5 }, (_, i) => person(i + 7, 'P' + i, 10)) });
      expect([...page.querySelectorAll('[data-tab]')].map(text)).toEqual(['Receipt', 'History']);
      expect(seenAt(1366).list).toBeTrue();
    });

    it('stay at the top, with nothing showing above them', async () => {
      await openDialog();
      const copy = renderAtWidth(page.querySelector('dialog')!, 1366);
      const dialog = copy.querySelector('dialog')!;
      dialog.close();
      dialog.style.maxHeight = '400px';
      dialog.showModal();
      const scroller = dialog.children[1];
      scroller.scrollTop = 150;
      expect(scroller.scrollTop).toBe(150);
      const tabs = copy.querySelector('[aria-label=Details]')!;
      const { top, left, width } = scroller.getBoundingClientRect();
      for (const y of [1, 10, 30]) expect(tabs.contains(copy.elementFromPoint(left + width / 2, top + y))).withContext(`${y}px below the title`).toBeTrue();
      copy.defaultView!.frameElement!.remove();
    });

    it('are not on a phone: the history is below the receipt', async () => {
      await openDialog();
      expect(seenAt(412)).toEqual(jasmine.objectContaining({ tabs: false, receipt: true, heading: true, history: false }));
      await click('History');
      http.expectOne(`${EXPENSE}/23/history`).flush({ events: [added], more: false });
      await refresh();
      expect(seenAt(412)).toEqual(jasmine.objectContaining({ tabs: false, receipt: true, heading: true, history: true }));
    });

    it('are in a panel too', async () => {
      await answer({ splits: Array.from({ length: 6 }, (_, i) => person(i + 7, 'P' + i, 10)) });
      const seen = (selector: string) => {
        const copy = renderAtWidth(page, 1366);
        const result = copy.querySelector(selector)!.checkVisibility({ visibilityProperty: true });
        copy.defaultView!.frameElement!.remove();
        return result;
      };
      expect([...page.querySelectorAll('[data-tab]')].map(text)).toEqual(['Receipt', 'People', 'History']);
      expect(seen('app-receipt')).toBeTrue();
      await click('People');
      expect(pressed()).toEqual(['false', 'true', 'false']);
      expect(seen('app-receipt')).toBeFalse();
      await click('History');
      http.expectOne(`${EXPENSE}/23/history`).flush({ events: [added], more: false });
      await refresh();
      expect(seen('ol')).toBeTrue();
    });
  });

  describe('edit', () => {
    it("on the group's page: opens with the members it has, and the group's name only closes the details", async () => {
      const close = jasmine.createSpy();
      fixture.componentInstance.close.subscribe(close);
      fixture.componentRef.setInput('group', { groupId: 1, groupName: 'Goa trip', members: MEMBERS });
      fixture.componentRef.setInput('onGroupPage', true);
      await answer();
      await click('Goa trip');
      expect(close).toHaveBeenCalledTimes(1);
      expect(page.querySelector('dl a')).toBeNull();
      await click('Edit expense');
      http.expectNone(GROUP);
      await until(() => (fixture.detectChanges(), !!form()), 3000);
      expect(form()!.members!.length).toBe(4);
      http.expectOne(`${EXPENSE}/23`);
      http.match(`${EXPENSE}/capabilities`);
    });

    it('asks for the group only when Edit is clicked, once', async () => {
      await answer();
      http.expectNone(GROUP);
      button('Edit expense').click();
      await click('Edit expense');
      http.expectOne(GROUP).flush({ members: MEMBERS });
      await until(() => (fixture.detectChanges(), !!form()), 3000);
      http.match(() => true);
      expect(form()!.splitMembers.length).toBe(4);
    });

    it('saves the filled form once and shows the new values', async () => {
      await answer();
      await openForm();
      expect(text(page.querySelector('app-expense-modal'))).toContain('Goa trip');
      form()!.description = 'Dinner on the beach';
      form()!.saveExpense();
      await refresh();
      expect(form()!.saving).toBeTrue();
      const request = http.expectOne(UPDATE);
      expect(request.request.body).toEqual(jasmine.objectContaining({ expenseId: 23, groupId: 1, name: 'Dinner on the beach', amount: 3860 }));
      request.flush({});
      await refresh();
      expect(form()).toBeUndefined();
      expect(shown).toHaveBeenCalledOnceWith('Expense saved', 'success');
      await answer({ name: 'Dinner on the beach' });
      expect(text(page.querySelector('h3'))).toBe('Dinner on the beach');
    });

    it('stays open and filled in when saving fails', async () => {
      await answer();
      await openForm();
      expectSavedOnce(fixture, http, 'app-expense-modal', UPDATE, 'Save changes', () => form()!.description = 'Lunch');
    });

    it('shows in the form why saving failed, until the next try', async () => {
      const problem = () => text(page.querySelector('app-expense-modal [role=alert]'));
      await answer();
      await openForm();
      form()!.saveExpense();
      form()!.saveExpense(); // a double click, before the button is disabled
      http.expectOne(UPDATE).flush({ message: 'Dev is not in this group' }, { status: 400, statusText: 'Bad Request' });
      await refresh();
      expect(problem()).toBe('Dev is not in this group');
      expect(shown).not.toHaveBeenCalled();
      form()!.saveExpense();
      await refresh();
      expect(problem()).toBe('');
      http.expectOne(UPDATE).error(new ProgressEvent('error'));
      await refresh();
      expect(problem()).toBe('Could not save the expense. Please try again.');
    });

    it('sends the same key when the same edit is tried again, and a new one when the form is opened again', async () => {
      const keys: (string | null)[] = [];
      const save = async (finish: (request: TestRequest) => void) => {
        form()!.saveExpense();
        const request = http.expectOne(UPDATE);
        keys.push(request.request.headers.get('Idempotency-Key'));
        expect(request.request.body.idempotencyKey).toBeUndefined();
        finish(request);
        await refresh();
      };
      await answer();
      await openForm();
      await save(request => request.error(new ProgressEvent('error')));
      await save(request => request.flush({}));
      await answer();
      await click('Edit expense');
      http.expectOne(GROUP).flush({ groupId: 1, name: 'Goa trip', members: MEMBERS });
      await until(() => (fixture.detectChanges(), !!form()), 3000);
      await answer();
      await save(request => request.flush({}));
      await answer();
      expect(keys[0]).toBeTruthy();
      expect(keys[1]).toBe(keys[0]);
      expect(keys[2]).not.toBe(keys[0]);
    });

    it('says why the form does not open', async () => {
      await answer();
      await click('Edit expense');
      http.expectOne(GROUP).flush('You are not in this group', { status: 400, statusText: 'x' });
      await refresh();
      expect(text(page.querySelector('[role=alert]'))).toBe('You are not in this group');
      await click('Edit expense');
      http.expectOne(GROUP);
    });

    it('does not open the form for an expense that is not shown any more', async () => {
      await answer();
      await click('Edit expense');
      const people = http.expectOne(GROUP);
      fixture.componentRef.setInput('expenseId', 24);
      await refresh();
      expect(people.cancelled).toBeTrue();
      await answer({}, 24);
      expect(button('Edit expense').getAttribute('aria-busy')).toBe('false');
    });
  });

  describe('a deleted expense', () => {
    const answerDeleted = async () => {
      http.expectOne(`${EXPENSE}/23`).flush({}, { status: 404, statusText: 'x' });
      http.expectOne(`${EXPENSE}/23/deleted`).flush({ data: { ...DINNER, deletedAt: '2026-12-22T18:40:00', deletedBy: { userId: 8, userName: 'Kabir' } } });
      await refresh();
    };

    it('is shown with who deleted it, its history and Restore only', async () => {
      await answerDeleted();
      expect(text()).toContain('Deleted by Kabir, Today');
      expect(text()).not.toContain('Your share');
      expect(list('Paid by')).toEqual(['Meera ₹3,860.00']);
      button('History').click();
      await refresh();
      expect(text()).toContain('Loading history');
      expect([button('Edit expense'), button('Delete')]).toEqual([undefined!, undefined!]);
      expect(button('Restore expense')).toBeDefined();
    });

    it('is restored once, then shown as usual', async () => {
      await answerDeleted();
      await click('Restore expense');
      expect(button('Restoring expense').disabled).toBeTrue();
      http.expectOne({ method: 'POST', url: `${EXPENSE}/23/restore` }).flush({ restored: true });
      expect(shown).toHaveBeenCalledOnceWith('Expense restored', 'success');
      await answer();
      expect(text()).toContain('Your share₹965.00');
      expect(document.activeElement).toBe(button('Edit expense'));
    });

    it('says why it is not restored, and tries again with the same key', async () => {
      await answerDeleted();
      const keys: (string | null)[] = [];
      for (const body of ['Dev is no longer in this group.', '']) {
        await click('Restore expense');
        const request = http.expectOne(`${EXPENSE}/23/restore`);
        keys.push(request.request.headers.get('Idempotency-Key'));
        request.flush(body, { status: body ? 400 : 503, statusText: 'x' });
        await refresh();
        expect(text(page.querySelector('[role=alert]'))).toBe(body || 'Could not restore the expense. Please try again.');
      }
      expect(keys[0]).toBeTruthy();
      expect(keys[1]).toBe(keys[0]);
    });

    it('is gone when the API has not kept it', async () => {
      http.expectOne(`${EXPENSE}/23`).flush({}, { status: 404, statusText: 'x' });
      http.expectOne(`${EXPENSE}/23/deleted`).flush({}, { status: 404, statusText: 'x' });
      await refresh();
      expect(text()).toContain("This expense was deleted, or you're not in its group.");
    });
  });

  describe('delete', () => {
    it('asks first, and keeps it', async () => {
      await answer();
      await click('Delete');
      expect(text()).toContain("Delete this expense? Everyone's balance is worked out again without it. You can restore it from Activity.");
      expect(document.activeElement).toBe(button('Keep it'));
      await click('Keep it');
      expect(document.activeElement).toBe(button('Delete'));
      expect(button('Delete expense')).toBeUndefined();
    });

    it('deletes it once and does not ask for it again', async () => {
      await answer();
      await click('Delete');
      await click('Delete expense');
      expect(button('Deleting expense').disabled).toBeTrue();
      http.expectOne(DELETE).flush({});
      await refresh();
      expect(deleted).toHaveBeenCalledOnceWith(23);
      expect(shown).toHaveBeenCalledOnceWith('Expense deleted', 'success', undefined, { label: 'Undo', run: jasmine.any(Function) });
    });

    describe('undo', () => {
      const RESTORE = `${EXPENSE}/23/restore`;
      let undo: () => void;
      const failed = (status: number, body: unknown = '') => http.expectOne(RESTORE).flush(body as string, { status, statusText: 'x' });

      beforeEach(async () => {
        await answer();
        await click('Delete');
        await click('Delete expense');
        http.expectOne(DELETE).flush({});
        undo = shown.calls.mostRecent().args[3].run;
        fixture.destroy(); // the page is left
        shown.calls.reset();
      });

      it('restores it, and tells every page', () => {
        const changed = jasmine.createSpy();
        TestBed.inject(SplitzService).changed$.subscribe(changed);
        undo();
        http.expectOne(RESTORE).flush({ restored: true });
        expect(changed).toHaveBeenCalledTimes(1);
        expect(shown).toHaveBeenCalledOnceWith('Expense restored', 'success');
      });

      it('says when someone else was faster', () => {
        undo();
        http.expectOne(RESTORE).flush({ restored: false });
        expect(shown).toHaveBeenCalledOnceWith('The expense was already restored', 'info');
      });

      it('offers to try again with the same key when there was no answer', () => {
        undo();
        const first = http.expectOne(RESTORE);
        first.error(new ProgressEvent('error'));
        expect(shown).toHaveBeenCalledOnceWith(jasmine.stringContaining("Undo wasn't confirmed"), 'error', undefined, { label: 'Try again', run: jasmine.any(Function) });
        shown.calls.mostRecent().args[3].run();
        const second = http.expectOne(RESTORE);
        expect(first.request.headers.get('Idempotency-Key')).toBeTruthy();
        expect(second.request.headers.get('Idempotency-Key')).toBe(first.request.headers.get('Idempotency-Key'));
      });

      for (const [status, message] of [[408, "Undo wasn't confirmed"], [409, "Undo wasn't confirmed"], [429, 'Wait a moment']] as const) {
        it(`can be tried again with the same key after ${status}`, () => {
          undo();
          const first = http.expectOne(RESTORE);
          first.flush('', { status, statusText: 'x' });
          expect(shown).toHaveBeenCalledOnceWith(jasmine.stringContaining(message), 'error', undefined, { label: 'Try again', run: jasmine.any(Function) });
          shown.calls.mostRecent().args[3].run();
          expect(http.expectOne(RESTORE).request.headers.get('Idempotency-Key')).toBe(first.request.headers.get('Idempotency-Key')!);
        });
      }

      it('shows why the API refused', () => {
        undo();
        failed(400, 'Dev is no longer in this group.');
        expect(shown).toHaveBeenCalledOnceWith('Dev is no longer in this group.', 'error');
      });

      it('sends nothing for someone else', () => {
        TestBed.inject(SplitzService).setUserId(8);
        undo();
        http.expectNone(RESTORE);
      });
    });

    it('shows why the API refused', async () => {
      await answer();
      await click('Delete');
      await click('Delete expense');
      http.expectOne(DELETE).flush('Dev left the group', { status: 400, statusText: 'x' });
      await refresh();
      expect(text(page.querySelector('[role=alert]'))).toBe('Dev left the group');
      expect(deleted).not.toHaveBeenCalled();
      expect(document.activeElement).toBe(button('Delete expense'));
      expect(button('Delete expense').disabled).toBeFalse();
    });

    it('forgets the question when another expense is shown', async () => {
      await answer();
      await click('Delete');
      fixture.componentRef.setInput('expenseId', 24);
      await refresh();
      await answer({}, 24);
      expect(button('Delete expense')).toBeUndefined();
    });

    for (const [name, leave] of [
      ['leaving the page', () => fixture.destroy()], ['signing out', () => TestBed.inject(SplitzService).setUserId(8)]
    ] as const) {
      it(`does nothing with an answer after ${name}`, async () => {
        await answer();
        await click('Delete');
        await click('Delete expense');
        leave();
        const request = http.expectOne(DELETE);
        expect(request.cancelled).withContext('it still has to be deleted').toBeFalse();
        request.flush({});
        expect(deleted).not.toHaveBeenCalled();
        expect(shown).not.toHaveBeenCalled();
      });
    }
  });

  it('shows every amount in the currency of the group, also in the history', async () => {
    http.match(() => true);
    fixture.componentRef.setInput('expenseId', 24);
    fixture.detectChanges();
    http.expectOne(`${EXPENSE}/24`).flush({ data: { ...DINNER, expenseId: 24, currency: 'USD' } });
    fixture.detectChanges();
    page.querySelector<HTMLButtonElement>('app-expense-history h3 button')!.click();
    fixture.detectChanges();
    http.expectOne(r => r.url === `${EXPENSE}/24/history`).flush({ more: false, events: [{
      id: 1, type: 'added', createdAt: '2026-12-12T18:40:00', name: 'Dinner', amount: 3860, user: { userId: 8, userName: 'Kabir' }, details: null, changes: null }] });
    fixture.detectChanges();
    expect(page.querySelector('app-receipt')!.textContent).toContain('$965.00');
    expect(page.querySelector('app-expense-history')!.textContent).toContain('$3,860.00');
    expect(page.textContent).not.toContain('₹');
  });
});

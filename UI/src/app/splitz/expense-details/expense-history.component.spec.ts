import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { environment } from '../../../environments/environment';
import { ExpenseHistoryComponent } from './expense-history.component';

const URL = `${environment.apiBaseUrl}${environment.endpoints.GET_EXPENSE_DETAILS}/23/history`;
const [ASHA, BEN, CHEN] = [[7, 'Asha'], [8, 'Ben'], [9, 'Chen']].map(([userId, userName]) => ({ userId: userId as number, userName: userName as string }));
const NONE = { name: null, amount: null, category: null, paidBy: null, payers: [], shares: [] };
const event = (id: number, more: object = {}) => ({ id, type: 'updated', user: ASHA, createdAt: '2026-12-22T18:20:00', name: 'Dinner', amount: 900, details: null, changes: null, ...more });
const ADDED = event(1, {
  type: 'added', details: { category: 1, payers: [{ ...ASHA, amount: 900 }], shares: [ASHA, BEN, CHEN].map(person => ({ ...person, amount: 300 })) }
});

describe('ExpenseHistoryComponent', () => {
  let fixture: ComponentFixture<ExpenseHistoryComponent>;
  let http: HttpTestingController;
  let page: HTMLElement;

  beforeEach(() => {
    spyOn(Date, 'now').and.returnValue(Date.parse('2026-12-23T08:30:00Z'));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ExpenseHistoryComponent);
    page = fixture.nativeElement;
    document.body.append(page);
    show({ expenseId: 23 });
    http.expectNone(URL);
    press('History');
  });
  afterEach(() => http.verify());

  const show = (expense: object) => {
    fixture.componentRef.setInput('expense', expense);
    fixture.componentRef.setInput('me', 7);
    fixture.detectChanges();
  };
  const text = (element: Element | null | undefined) => element?.textContent!.replace(/\s+/g, ' ').trim() ?? '';
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => text(b) === label);
  const press = (label: string) => { button(label)!.click(); fixture.detectChanges(); };
  const answer = (events: object[], more = false, url = URL) => { http.expectOne(url).flush({ events, more }); fixture.detectChanges(); };
  const events = () => [...page.querySelectorAll('li[data-event]')].map(li => [text(li.querySelector('h4')), ...[...li.querySelectorAll('[data-line]')].map(text)]);

  it('is closed at first, and loads once it is opened', () => {
    answer([]);
    show({ expenseId: 24 });
    expect(button('History')!.getAttribute('aria-expanded')).toBe('false');
    http.expectNone(() => true);
    show({ expenseId: 23 });
    press('History');
    expect(button('History')!.getAttribute('aria-expanded')).toBe('true');
    expect(page.querySelector(`#${button('History')!.getAttribute('aria-controls')}`)).not.toBeNull();
    expect(text(page)).toContain('Loading history');
    expect(page.querySelector('[role=status], [role=alert], [aria-live]')).toBeNull();
    answer([ADDED]);
    expect(events().length).toBe(1);
  });

  it('has an id of its own, also next to another one', () => {
    http.expectOne(URL);
    const other = TestBed.createComponent(ExpenseHistoryComponent);
    other.componentRef.setInput('expense', { expenseId: 23 });
    other.componentRef.setInput('me', 7);
    other.detectChanges();
    const ids = [page, other.nativeElement as HTMLElement].map(shown => shown.querySelector('button')!.getAttribute('aria-controls'));
    expect(ids[0]).not.toBe(ids[1]);
    expect(other.nativeElement.querySelector(`#${ids[1]}`)).not.toBeNull();
  });

  it('can be closed, and opened without asking again', () => {
    answer([ADDED]);
    press('History');
    expect(button('History')!.getAttribute('aria-expanded')).toBe('false');
    expect(events()).toEqual([]);
    press('History');
    expect(events().length).toBe(1);
  });

  it('is closed again for another expense, without the events of the one before', () => {
    answer([ADDED]);
    show({ expenseId: 24 });
    expect(button('History')!.getAttribute('aria-expanded')).toBe('false');
    press('History');
    expect(events()).toEqual([]);
    answer([event(8)], false, URL.replace('23', '24'));
    expect(events().length).toBe(1);
  });

  it('shows who added and edited it, with old and new values', () => {
    answer([event(2, {
      user: BEN, changes: { ...NONE, shares: [{ ...ASHA, from: 300, to: 450 }, { ...BEN, from: 300, to: 450 }, { ...CHEN, from: 300, to: null }] }
    }), ADDED]);
    expect(events()).toEqual([
      ['Ben edited this', 'Your share: ₹300.00 to ₹450.00', "Ben's share: ₹300.00 to ₹450.00", 'No longer in the split: Chen (was ₹300.00)'],
      ['You added this', 'Dinner: ₹900.00', 'Category: Food', 'Paid by: you', 'Split between 3 people: you ₹300.00, Ben ₹300.00, Chen ₹300.00']
    ]);
    expect(text(page.querySelector('time'))).toBe('Yesterday, 11:50 pm');
    expect(page.querySelector('time')!.getAttribute('datetime')).toBe('2026-12-22T18:20:00.000Z');
  });

  it('has an icon for each kind of event, and old values crossed out', () => {
    answer([event(5, { type: 'restored' }), event(4, { type: 'deleted' }), event(3, { type: 'archived' }), event(2, { changes: { ...NONE, amount: { from: 800, to: 900 } } }), ADDED]);
    const looks = [...page.querySelectorAll('app-tile')].map(tile => tile.className.match(/bg-\S+/)![0]);
    expect(looks).toEqual(['bg-travel-bg', 'bg-err-bg', 'bg-tint', 'bg-transport-bg', 'bg-get-bg']);
    expect([...page.querySelectorAll('.line-through')].map(text)).toEqual(['₹800.00']);
    expect(events()[3]).toEqual(['You edited this', 'Total: ₹800.00 to ₹900.00']);
  });

  it('folds the shares of more than 5 people, but not your own', () => {
    const crowd = Array.from({ length: 7 }, (_, i) => ({ userId: 7 + i, userName: 'P' + i }));
    answer([
      event(2, { changes: { ...NONE, shares: crowd.map(person => ({ ...person, from: 10, to: 20 })) } }),
      event(1, { type: 'added', details: { category: 1, payers: [{ ...crowd[1], amount: 70 }], shares: crowd.map(person => ({ ...person, amount: 10 })) } })
    ]);
    const folds = [...page.querySelectorAll('details')];
    expect(folds.map(fold => [fold.open, text(fold.querySelector('summary')), fold.querySelectorAll('p').length])).toEqual([[false, 'Shares of 6 other people', 6], [false, 'Split between 7 people', 7]]);
    expect(events()[0][1]).toBe('Your share: ₹10.00 to ₹20.00');
    expect([...folds[0].querySelectorAll('p')].map(text)[0]).toBe("P1's share: ₹10.00 to ₹20.00");
    expect([...folds[1].querySelectorAll('p')].map(text)[0]).toBe('You: ₹10.00');
  });

  it('names the folded shares without "other" when yours is not one of the changes', () => {
    answer([event(2, { changes: { ...NONE, shares: Array.from({ length: 6 }, (_, i) => ({ userId: 20 + i, userName: 'P' + i, from: 10, to: 20 })) } })]);
    expect(text(page.querySelector('summary'))).toBe('Shares of 6 people');
  });

  it('shows every other change, as text', () => {
    answer([event(3, {
      changes: {
        name: { from: 'Dinner', to: '<img src=x>' }, amount: { from: 900, to: 1000 }, category: { from: 1, to: 2 }, paidBy: { from: ASHA, to: BEN },
        payers: [{ ...ASHA, from: 900, to: null }, { ...BEN, from: null, to: 600 }, { ...CHEN, from: 100, to: 400 }], shares: [{ userId: 9, userName: null, from: null, to: 5 }]
      }
    })]);
    expect(events()[0]).toEqual(['You edited this', 'Name: "Dinner" to "<img src=x>"', 'Total: ₹900.00 to ₹1,000.00', 'Category: Food to Travel',
      'No longer paying: you (was ₹900.00)', 'Now paying: Ben, ₹600.00', 'Chen paid: ₹100.00 to ₹400.00', 'Added to the split: someone, ₹5.00']);
    expect(page.querySelector('img')).toBeNull();
  });

  it('shows a changed date, and that the note changed', () => {
    answer(['added', 'changed', 'removed'].map((note, i) => event(5 - i, { changes: { ...NONE, note } }))
      .concat(event(2, { changes: { ...NONE, expenseDate: { from: '2026-12-23', to: '2025-12-31' }, note: null } })));
    expect(events().map(([, ...lines]) => lines)).toEqual([['Note added'], ['Note changed'], ['Note removed'], ['Date: Wed 23 Dec 2026 to Wed 31 Dec 2025']]);
  });

  it('names the main payer only when nothing else about the payers changed', () => {
    answer([event(3, { changes: { ...NONE, paidBy: { from: ASHA, to: BEN } } })]);
    expect(events()[0].slice(1)).toEqual(['Main payer: you to Ben']);
  });

  it('says when nothing changed, when it is not known, and lists several payers', () => {
    answer([event(5, { changes: NONE }), event(4), event(2, { type: 'added', name: 'Old', amount: 90 }),
      event(1, { type: 'added', details: { category: 77, payers: [{ ...ASHA, amount: 500 }, { ...BEN, amount: 400 }], shares: [{ ...BEN, amount: 900 }] } }), event(0, { type: 'archived', createdAt: null })]);
    expect(events()).toEqual([
      ['You edited this', 'No changes'],
      ['You edited this', 'Dinner: ₹900.00', "What changed wasn't recorded"],
      ['You added this', 'Old: ₹90.00'],
      ['You added this', 'Dinner: ₹900.00', 'Paid by: you ₹500.00, Ben ₹400.00', 'Split between 1 person: Ben ₹900.00'],
      ['You archived this', 'Dinner: ₹900.00']
    ]);
    expect(page.querySelectorAll('time').length).toBe(4);
  });

  it('loads earlier events after the last one, and moves the focus there', async () => {
    answer([event(9), event(8)], true);
    press('Show earlier');
    expect(button('Show earlier')!.getAttribute('aria-busy')).toBe('true');
    press('Show earlier');
    answer([event(3), ADDED], false, `${URL}?before=8`);
    await fixture.whenStable();
    expect(events().length).toBe(4);
    expect(document.activeElement).toBe(page.querySelectorAll('li[data-event]')[2]);
    expect(button('Show earlier')).toBeUndefined();
  });

  it('can be asked again after a failure, also for earlier events', () => {
    http.expectOne(URL).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text(page.querySelector('[role=status]'))).toBe("Couldn't load the history");
    press('Try again');
    answer([event(9)], true);
    press('Show earlier');
    http.expectOne(`${URL}?before=9`).error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(events().length).toBe(1);
    press('Try again');
    answer([ADDED], false, `${URL}?before=9`);
    expect(events().length).toBe(2);
    expect(page.querySelector('[role=status]')).toBeNull();
  });

  it('is loaded again when the expense was, and only while it is open', () => {
    http.expectOne(URL);
    show({ expenseId: 23, name: 'Edited' });
    answer([event(2), ADDED]); // the first request was given up
    expect(events().length).toBe(2);
    press('History');
    show({ expenseId: 23, name: 'Edited again' });
    http.expectNone(URL);
    press('History');
    answer([event(3), event(2), ADDED]);
    expect(events().length).toBe(3);
  });
});

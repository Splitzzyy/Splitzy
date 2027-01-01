import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../../../environments/environment';
import { routes } from '../../app.routes';
import { until } from '../../testing/http-testing';
import { renderAtWidth } from '../../testing/render-at-width';
import { expectSavedOnce } from '../../testing/save-once';
import { FILLS_PAGE } from '../services/api-availability.service';
import { SplitzService } from '../services/splitz.service';
import { Idempotent } from '../utils/idempotency.util';
import { ToastAction } from '../splitz.model';
import { ExpenseModalComponent } from './expense-modal/expense-modal.component';
import { SettleupComponent } from './settleup/settleup.component';

const { DASHBOARD, RECENT, REMIND, SETTLEUP, EXPENSE, CREATE_GROUP, GROUP, GET_EXPENSE_DETAILS, UPDATE_EXPENSE, DELETE_EXPENSE } = Object.fromEntries(
  Object.entries(environment.endpoints).map(([name, path]) => [name, environment.apiBaseUrl + path])) as typeof environment.endpoints;
const GOA = { groupId: 1, groupName: 'Goa trip', netBalance: 5950 };
const FLAT = { groupId: 2, groupName: 'Flat 302', netBalance: -2180.5 };
const LUNCH = { groupId: 3, groupName: 'Office lunches', netBalance: 0 };
const ME = { id: 7, name: 'Ananya Nair' };
const RIYA = { id: 8, name: 'Riya', amount: 2180.5, groups: [{ groupId: 2, groupName: 'Flat 302', amount: -2180.5 }] };
const DEV = { id: 9, name: 'Dev', amount: 3810, groups: [{ groupId: 1, groupName: 'Goa trip', amount: 4000 }, { groupId: 2, groupName: 'Flat 302', amount: -190 }] };
const MEERA = { id: 10, name: 'Meera', amount: 1090 };
const KABIR = { id: 11, name: 'Kabir', amount: 1050 };
const NORMAL = {
  userId: 7, userName: 'Ananya Nair', totalBalance: 3769.5, youOwe: 2180.5, youAreOwed: 5950,
  oweTo: [RIYA], owedFrom: [KABIR, DEV, MEERA], groupWiseSummary: [GOA, FLAT, LUNCH]
};
const FEED_URL = RECENT + '?limit=4';
const NOW = Date.parse('2026-12-23T08:30:00Z'); // Wednesday 23 December 2026, 14:00 in India
const item = (more: object) => ({
  actor: 'Riya', action: 'added', expenseName: 'Electricity bill', groupName: 'Flat 302', createdAt: '2026-12-23T08:00:00', impact: { type: 'owe', amount: 880.5 },
  groupId: 2, expenseId: 23, category: 3, yourShare: 880.5, settlementId: null, paidToName: null, ...more
});
const BILL = item({});
const PAYMENT = item({ actor: 'Dev', action: 'settleup', expenseName: 'Paid 2180.5', expenseId: null, category: null, yourShare: null, settlementId: 5, paidToName: 'Riya', impact: { type: 'info', amount: 2180.5 } });
const GROCERIES = item({ expenseName: 'Groceries', expenseId: 22, category: 1, yourShare: 1300, createdAt: '2026-12-21T08:00:00' });
const JOINED = item({ actor: 'Kabir', action: 'joined', expenseName: 'via link', expenseId: null, category: null, yourShare: null, impact: { type: 'info', amount: 0 }, createdAt: '2026-12-22T08:00:00' });
const OLDER = [21, 20, 19].map(expenseId => item({ expenseId, expenseName: `Older ${expenseId}`, createdAt: `2026-12-${expenseId - 9}T08:00:00` }));
const FEED = [BILL, PAYMENT, JOINED, GROCERIES];
const SETTLED = {
  ...NORMAL, totalBalance: 0, youOwe: 0, youAreOwed: 0, oweTo: [], owedFrom: [],
  groupWiseSummary: [GOA, FLAT, LUNCH].map(group => ({ ...group, netBalance: 0 }))
};

// Home in its frame, which has the forms for an expense and a group, with the real routes
describe('DashboardComponent', () => {
  let fixture: ComponentFixture<unknown>;
  let http: HttpTestingController;
  let page: HTMLElement;
  let show: jasmine.Spy;

  beforeEach(async () => {
    localStorage.clear();
    Object.entries({ userId: '7', userName: 'Ananya Nair', token: 'x' }).forEach(([key, value]) => localStorage.setItem(key, value));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter(routes)] });
    http = TestBed.inject(HttpTestingController);
    show = spyOn(TestBed.inject(SplitzService), 'show');
    spyOn(Date, 'now').and.returnValue(NOW);
    fixture = (await RouterTestingHarness.create('/dashboard')).fixture;
    page = fixture.nativeElement;
    fixture.detectChanges();
  });

  afterEach(() => localStorage.clear());

  /** Answers the one dashboard request that is running. */
  const answer = (data: object = NORMAL) => {
    http.expectOne(DASHBOARD).flush(data);
    fixture.detectChanges();
  };
  const home = () => page.querySelector('app-dashboard')!;
  /** The texts of all its elements, with a space between two of them */
  const text = (element?: Element | null): string => !element ? '' : [...element.childNodes]
    .map(node => node.nodeType === Node.ELEMENT_NODE ? text(node as Element) : node.nodeType === Node.TEXT_NODE ? node.textContent!.replace(/\s+/g, ' ').trim() : '').filter(Boolean).join(' ');
  const all = (selector: string, root: Element = home()) => [...root.querySelectorAll<HTMLElement>(selector)];
  const button = (label: string, root?: Element) => all('button', root).find(b => text(b) === label)!;
  const click = (label: string, root?: Element) => { button(label, root).click(); fixture.detectChanges(); };
  const section = (title: string) => all('section').find(s => text(s.querySelector('h2')) === title)!;
  const rows = (title: string) => all('li', section(title)).map(text);
  const row = (name: string) => all('li', section('People')).find(li => text(li).includes(name))!;
  /** Label, amount and note of the three balance cards */
  const cards = () => all('h2').filter(title => title.nextElementSibling?.matches('p.tabular-nums')).map(title => text(title.parentElement));
  /** Answers the one request for the latest activity that is running. */
  const feed = (items: object[] = FEED) => {
    http.expectOne(FEED_URL).flush(items);
    fixture.detectChanges();
  };
  const activity = () => all('app-activity-row').map(text);
  const form = () => fixture.debugElement.query(By.directive(SettleupComponent))?.componentInstance as SettleupComponent | undefined;
  const url = () => TestBed.inject(Router).url;

  describe('shows', () => {
    it('the balances, first whom you owe and then by amount, and the groups', () => {
      answer();
      expect(text(home().querySelector('h1'))).toBe('Hi, Ananya');
      expect(cards()).toEqual(["Overall, you're owed ₹3,769.50 Across all your groups", 'You owe ₹2,180.50 to 1 person', "You're owed ₹5,950.00 by 3 people"]);
      expect(rows('People')).toEqual(['R Riya You owe ₹2,180.50 in Flat 302 Settle up', 'D Dev Owes you ₹3,810.00 across 2 groups Got paid Remind',
        'M Meera Owes you ₹1,090.00 Got paid Remind', 'K Kabir Owes you ₹1,050.00 Got paid Remind']);
      expect(rows('Groups')).toEqual(['Goa trip You get ₹5,950.00', 'Flat 302 You owe ₹2,180.50', 'Office lunches Settled']);
      expect(all('a', section('Groups')).map(a => a.getAttribute('href'))).toEqual(['/group/7/1', '/group/7/2', '/group/7/3']);
    });

    it('that you owe more than you are owed, and one person who owes you', () => {
      answer({ ...NORMAL, totalBalance: -1090.5, youAreOwed: 1090, owedFrom: [MEERA] });
      expect(cards()).toEqual(['Overall, you owe ₹1,090.50 Across all your groups', 'You owe ₹2,180.50 to 1 person', "You're owed ₹1,090.00 by 1 person"]);
    });

    it('both people when you owe one as much as the other owes you', () => {
      answer({ ...NORMAL, totalBalance: 0, youOwe: 1090, youAreOwed: 1090, oweTo: [{ ...RIYA, amount: 1090 }], owedFrom: [MEERA] });
      expect(cards()[0]).toBe("Overall, you're even ₹0.00 Across all your groups");
      expect(rows('People')).toEqual(['R Riya You owe ₹1,090.00 in Flat 302 Settle up', 'M Meera Owes you ₹1,090.00 Got paid Remind']);
      expect(text(home())).not.toContain('Nobody owes you');
    });

    it('that everything is settled, without People', () => {
      answer(SETTLED);
      expect(cards()).toEqual(["You're all settled ₹0.00 Across all your groups", 'You owe ₹0.00 to nobody', "You're owed ₹0.00 by nobody"]);
      expect(section('People')).toBeUndefined();
      expect(text(home())).toContain('Nobody owes you, and you owe nobody.');
      expect(rows('Groups')).toEqual(['Goa trip Settled', 'Flat 302 Settled', 'Office lunches Settled']);
    });

    it('red only when you owe something, and green only when you are owed something', () => {
      const colors = () => ['.bg-owe-bg', '.bg-get-bg'].map(color => all(color).length);
      answer();
      expect(colors()).toEqual([1, 1]);
      TestBed.inject(SplitzService).paymentChanged.next(2);
      answer({ ...NORMAL, youOwe: 0, oweTo: [] });
      expect(colors()).toEqual([0, 1]);
      TestBed.inject(SplitzService).paymentChanged.next(2);
      answer(SETTLED);
      expect(colors()).toEqual([0, 0]);
    });

    it('not that everything is settled when debts with one person cancel out between two groups', () => {
      answer({ ...SETTLED, groupWiseSummary: [{ ...GOA, netBalance: 50 }, { ...FLAT, netBalance: -50 }] });
      expect(cards()[0]).toContain("Overall, you're even");
      expect(text(home())).not.toContain('Nobody owes you');
    });

    it('how to start when there is no group', async () => {
      answer({ ...SETTLED, groupWiseSummary: [] });
      expect(text(home())).toBe('Hi, Ananya Start with a group Make one for a trip, a flat or a regular lunch. Add what people paid, and Splitzy works out who owes whom. '
        + 'Create a group Has someone already made one? Open the invite link they sent you.');
    });

    it('blocks while loading, already with the name', () => {
      expect(text(home())).toBe('Hi, Ananya Loading your balances');
      expect(all('[aria-busy=true]').length).toBe(1);
    });

    it('that loading failed, and tries again', () => {
      http.expectOne(DASHBOARD).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(text(home().querySelector('[role=alert]'))).toBe("Couldn't load your balances Check your connection and try again. Try again");
      click('Try again');
      expect(all('[role=alert]')).toEqual([]);
      answer();
      expect(cards().length).toBe(3);
    });

    it('what there is when the API leaves fields out', () => {
      answer({ userId: 7, userName: 'Ananya Nair', groupWiseSummary: [LUNCH] });
      expect(cards()[1]).toBe('You owe ₹0.00 to nobody');
      expect(text(home())).not.toMatch(/undefined|null|NaN/);
    });

    it("only Hi without a name, and the account's name after a Google login with another one", () => {
      localStorage.removeItem('userName');
      fixture.detectChanges();
      expect(text(home().querySelector('h1'))).toBe('Hi');
      localStorage.setItem('userName', 'Google Name');
      answer();
      expect(text(home().querySelector('h1'))).toBe('Hi, Ananya');
      expect(localStorage.getItem('userName')).toBe('Ananya Nair');
    });
  });

  describe('Settle up', () => {
    const debt = { groupId: 2, groupName: 'Flat 302', currency: 'INR', amount: 2180.5, from: ME, to: { id: 8, name: 'Riya' } };

    it('opens the form with this person, group and amount, and updates Home once after the payment', () => {
      answer();
      click('Settle up');
      expect(form()!.debts).toEqual([debt]);
      expect(text(page.querySelector('app-settleup'))).toContain('You pay Riya, in Flat 302');
      expect(page.querySelector<HTMLInputElement>('#settle-amount')!.value).toBe('2180.50');
      form()!.save();
      const sent = http.expectOne(SETTLEUP);
      expect(sent.request.body).toEqual({ groupId: 2, paidByUserId: 7, paidToUserId: 8, amount: 2180.5 });
      sent.flush({ settlementId: 5 });
      fixture.detectChanges();
      expect(form()).toBeUndefined();
      expect(cards().length).withContext('the page stays while it loads').toBe(3);
      answer({ ...NORMAL, totalBalance: 5950, youOwe: 0, oweTo: [] });
      expect(row('Riya')).toBeUndefined();
      http.expectNone(DASHBOARD);
    });

    for (const answered of [true, false]) {
      it(`shows the balances again after Undo, ${answered ? 'with' : 'also without'} an answer`, () => {
        answer();
        click('Settle up');
        form()!.save();
        http.expectOne(SETTLEUP).flush({ settlementId: 5 });
        answer({ ...NORMAL, oweTo: [] });
        (show.calls.mostRecent().args[3] as ToastAction).run();
        const undo = http.expectOne(`${environment.apiBaseUrl}/api/Settleup/5`);
        if (answered) undo.flush({});
        else undo.error(new ProgressEvent('error'));
        answer();
        expect(text(row('Riya'))).toContain('You owe ₹2,180.50');
      });
    }

    it('offers everything or one group when there are several, also where that person owes you', () => {
      answer({
        ...NORMAL, oweTo: [{ ...RIYA, groups: [
          { groupId: 1, groupName: 'Goa trip', amount: 19.5 }, { groupId: 2, groupName: 'Flat 302', amount: -2000 }, { groupId: 3, groupName: 'Office lunches', amount: -200 }] }]
      });
      click('Settle up');
      expect(form()!.debts).toEqual([{ ...debt, amount: 2000 }, { ...debt, groupId: 3, groupName: 'Office lunches', amount: 200 },
        { groupId: 1, groupName: 'Goa trip', currency: 'INR', amount: 19.5, from: { id: 8, name: 'Riya' }, to: ME }]);
      expect(text(page.querySelector('app-settleup'))).toContain('Settle everything with Riya ₹2,180.50 You pay Riya, for 3 groups together Or settle only one group Flat 302 You owe Riya ₹2,000.00 Office lunches');
      all('app-settleup li button', page)[1].click();
      fixture.detectChanges();
      expect(text(page.querySelector('app-settleup'))).toContain('You pay Riya, in Office lunches');
    });

    it('is Got paid for someone who owes you, and records that they paid you', () => {
      answer();
      click('Got paid', row('Dev'));
      expect(text(page.querySelector('app-settleup'))).toContain('Settle everything with Dev ₹3,810.00 Dev paid you, for 2 groups together Or settle only one group');
      form()!.saveAll();
      const sent = http.expectOne(environment.apiBaseUrl + '/api/Settleup/settle-person');
      expect(sent.request.body).toEqual({ paidByUserId: 9, paidToUserId: 7, amount: 3810, currency: 'INR' });
      sent.flush({ settlementIds: [5, 6] });
      expect(show.calls.mostRecent().args[0]).toBe('Dev paid you ₹3,810.00');
      answer({ ...NORMAL, owedFrom: [KABIR, MEERA] });
      expect(row('Dev')).toBeUndefined();
      http.expectNone(DASHBOARD);
    });

    it('is Got paid in the only group directly, also for a part', () => {
      answer({ ...NORMAL, owedFrom: [{ ...KABIR, groups: [{ groupId: 1, groupName: 'Goa trip', amount: 1050 }] }] });
      expect(text(row('Kabir'))).toContain('Owes you ₹1,050.00 in Goa trip');
      click('Got paid', row('Kabir'));
      expect(text(page.querySelector('app-settleup'))).toContain('Kabir paid you, in Goa trip');
      expect(text(page.querySelector('app-settleup'))).not.toContain('Settle everything');
      expect(page.querySelector<HTMLInputElement>('#settle-amount')!.value).toBe('1050.00');
      form()!.amount = '400.5';
      form()!.save();
      const sent = http.expectOne(SETTLEUP);
      expect(sent.request.body).toEqual({ groupId: 1, paidByUserId: 11, paidToUserId: 7, amount: 400.5 });
      sent.flush({ settlementId: 5 });
      expect(show.calls.mostRecent().args[0]).toBe('Kabir paid you ₹400.50');
    });

    it('with an older API without groups, Got paid opens the only group where you are owed something', async () => {
      answer();
      click('Got paid', row('Meera'));
      await fixture.whenStable();
      expect(form()).toBeUndefined();
      expect(url()).toBe('/group/7/1');
    });

    for (const [where, groups, goes] of [
      ['the only group where you owe something', [GOA, FLAT, LUNCH], '/group/7/2'],
      ['Groups when it can be in several', [FLAT, { ...LUNCH, netBalance: -10 }], '/all-groups']
    ] as const) {
      it(`with an older API without groups opens ${where}`, async () => {
        answer({ ...NORMAL, oweTo: [{ ...RIYA, groups: undefined }], groupWiseSummary: groups });
        click('Settle up');
        await fixture.whenStable();
        expect(form()).toBeUndefined();
        expect(url()).toBe(goes);
      });
    }

    it('stays open with what was typed when the balances are loaded again', () => {
      answer();
      click('Settle up');
      form()!.amount = '100';
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      answer({ ...NORMAL, totalBalance: 10, oweTo: [] });
      expect(form()!.amount).toBe('100');
    });

    it('closes without a request', async () => {
      answer();
      click('Settle up');
      all('app-settleup [aria-label=Close]', page)[0].click();
      await until(() => (fixture.detectChanges(), !form()));
      http.expectNone(DASHBOARD);
    });
  });

  describe('Remind', () => {
    beforeEach(() => answer());
    const press = (name: string) => { all('button', row(name))[1].click(); fixture.detectChanges(); };
    const state = (name: string) => { const [, b] = all('button', row(name)) as HTMLButtonElement[]; return [text(b), b.disabled]; };

    it('sends one request, then says Reminded and stays so when the balances are loaded again', () => {
      press('Dev');
      expect(state('Dev')).toEqual(['Sending', false]);
      press('Dev');
      const sent = http.expectOne(REMIND);
      expect(sent.request.body).toEqual({ owedUserId: 9, owedToUserId: 7, amount: 3810, currency: 'INR' });
      sent.flush({ success: true, amount: 3810 });
      fixture.detectChanges();
      expect(show.calls.allArgs()).toEqual([['Reminder sent to Dev', 'success']]);
      expect([state('Dev'), state('Meera')]).toEqual([['Reminded', true], ['Remind', false]]);
      http.expectNone(DASHBOARD);

      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      answer();
      expect(state('Dev')).toEqual(['Reminded', true]);
    });

    const message = 'You already reminded this person in the last 24 hours';
    for (const [name, respond, shown] of [
      ['refused', r => r.flush({ success: false, message }, { status: 400, statusText: 'Bad Request' }), message],
      ['refused with status 200', r => r.flush({ success: false, message }), message],
      ['offline', r => r.error(new ProgressEvent('error')), "The reminder wasn't sent. Please try again."]
    ] as [string, (request: TestRequest) => void, string][]) {
      it(`${name}: says why, and can be tried again`, () => {
        press('Dev');
        respond(http.expectOne(REMIND));
        fixture.detectChanges();
        expect(show.calls.allArgs()).toEqual([[shown, 'error', 5000]]);
        expect(state('Dev')).toEqual(['Remind', false]);
        press('Dev');
        http.expectOne(REMIND);
      });
    }
  });

  describe('Latest activity', () => {
    const DETAILS = `${GET_EXPENSE_DETAILS}/23`;
    const details = () => {
      http.expectOne(DETAILS).flush({ success: true, data: {
        expenseId: 23, name: 'Electricity bill', amount: 1761, category: 3, paidBy: { userId: 8, userName: 'Riya' },
        payments: [{ userId: 8, userName: 'Riya', amount: 1761 }], splits: [{ userId: 7, userName: 'Ananya', amount: 880.5 }, { userId: 8, userName: 'Riya', amount: 880.5 }],
        groupId: 2, groupName: 'Flat 302', createdAt: '2026-12-23T08:00:00', addedBy: null
      } });
      fixture.detectChanges();
    };
    const dialog = () => page.querySelector('app-expense-details dialog');
    const bill = () => all('[data-expense="23"]')[0];
    const openBill = () => {
      bill().focus();
      bill().click();
      fixture.detectChanges();
      details();
    };
    const focused = () => document.activeElement as HTMLElement;
    const closed = () => until(() => (fixture.detectChanges(), !dialog()));

    it('shows the newest 4 rows with their day, asked for together with the balances', () => {
      const [balances, latest] = [http.expectOne(DASHBOARD), http.expectOne(FEED_URL)];
      expect(latest.request.context.get(FILLS_PAGE)).withContext('never the "not responding" page').toBeFalse();
      balances.flush(NORMAL);
      fixture.detectChanges();
      expect(rows('People').length).withContext('People does not wait').toBe(4);
      expect(text(section('Latest activity'))).toBe('Latest activity See all Loading activity');
      latest.flush([...FEED, ...OLDER]); // an older API ignores the limit
      fixture.detectChanges();
      expect(activity()).toEqual(['Electricity bill Today, Flat 302 Your share −₹880.50', 'Dev paid Riya Today, Flat 302 ₹2,180.50',
        'Kabir joined Flat 302 via link Yesterday', 'Groceries Mon 21 Dec, Flat 302 Your share −₹1,300.00']);
      expect(all('app-activity-row button').length).withContext('expenses and payments open').toBe(3);
      expect(all('a', section('Latest activity'))[0].getAttribute('href')).toBe('/recent-activity');
    });

    it('says so when there is none yet', () => {
      answer(SETTLED);
      feed([]);
      expect(text(section('Latest activity'))).toBe('Latest activity See all Nothing here yet. Expenses and payments show up here.');
    });

    it('failing leaves the rest of Home, and can be tried again', () => {
      answer();
      http.expectOne(FEED_URL).flush(null, { status: 503, statusText: 'Service Unavailable' });
      fixture.detectChanges();
      expect(text(section('Latest activity'))).toBe("Latest activity See all Couldn't load activity Try again");
      expect(rows('People').length).toBe(4);
      expect(url()).toBe('/dashboard');
      click('Try again');
      expect(text(section('Latest activity'))).toContain('Loading activity');
      http.expectNone(DASHBOARD);
      feed();
      expect(activity().length).toBe(4);
      expect(all('[role=alert]')).toEqual([]);
    });

    it('is loaded again together with the balances when both failed', () => {
      http.expectOne(DASHBOARD).error(new ProgressEvent('error'));
      http.expectOne(FEED_URL).error(new ProgressEvent('error'));
      fixture.detectChanges();
      click('Try again');
      answer();
      feed();
      expect(activity().length).toBe(4);
    });

    it('keeps the rows when loading them again fails', () => {
      answer();
      feed();
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      http.expectOne(FEED_URL).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(activity().length).toBe(4);
      expect(text(section('Latest activity'))).toContain("Couldn't load activity");
    });

    it('opens an expense in a dialog and gives the focus back to its row', async () => {
      answer();
      feed();
      openBill();
      expect(text(dialog())).toContain('Electricity bill');
      expect(url()).toBe('/dashboard');
      all('[aria-label=Close]', dialog()!)[0].click();
      await closed();
      await fixture.whenStable();
      expect(focused()).toBe(bill());
      http.expectNone(FEED_URL);
    });

    it('opens a payment, and takes it out once it is undone', async () => {
      answer();
      feed();
      const press = (label: string) => { all('button', page.querySelector('app-payment-details')!).find(b => text(b) === label)!.click(); fixture.detectChanges(); };
      all('app-activity-row button').find(b => text(b).includes('Dev paid Riya'))!.click();
      fixture.detectChanges();
      expect(text(page.querySelector('app-payment-details h3'))).toBe('Dev paid Riya');
      press('Undo');
      press('Undo payment');
      http.expectOne(request => request.method === 'DELETE' && request.url.includes('/api/Settleup/')).flush({});
      fixture.detectChanges();
      expect(page.querySelector('app-payment-details')).toBeNull();
      expect(activity().length).toBe(3);
      answer();
      feed([BILL, JOINED, GROCERIES]);
      http.expectNone(FEED_URL);
    });

    it('follows an edit in the dialog with one request, and gives the focus to the title when the row is gone', async () => {
      answer();
      feed();
      openBill();
      TestBed.inject(SplitzService).onUpdateExpense({ expenseId: 23, idempotencyKey: 'k' } as Idempotent<object>).subscribe();
      http.expectOne(UPDATE_EXPENSE).flush({});
      answer();
      details();
      feed(OLDER);
      expect(dialog()).not.toBeNull();
      all('[aria-label=Close]', dialog()!)[0].click();
      await closed();
      await fixture.whenStable();
      expect(text(focused())).toBe('Latest activity');
    });

    it('takes a deleted expense out at once and loads the list once', async () => {
      answer();
      feed();
      openBill();
      const press = (label: string) => { all('button', page.querySelector('app-expense-details')!).filter(b => text(b) === label).pop()!.click(); fixture.detectChanges(); };
      press('Delete');
      await fixture.whenStable();
      press('Delete expense');
      http.expectOne(`${DELETE_EXPENSE}/23`).flush({});
      await fixture.whenStable();
      fixture.detectChanges();
      expect(dialog()).toBeNull();
      expect(activity().length).toBe(3);
      expect(text(focused())).toBe('Latest activity');
      answer();
      feed([PAYMENT, JOINED, GROCERIES, OLDER[0]]);
      expect(activity().length).toBe(4);
      http.expectNone(FEED_URL);
      http.expectNone(DETAILS);
    });

    for (const answered of [true, false]) {
      it(`follows a payment and its Undo ${answered ? 'with' : 'without'} an answer, one request each`, () => {
        answer();
        feed([BILL]);
        click('Settle up');
        form()!.save();
        http.expectOne(SETTLEUP).flush({ settlementId: 5 });
        fixture.detectChanges();
        feed([PAYMENT, BILL]);
        answer();
        expect(activity().length).toBe(2);
        (show.calls.mostRecent().args[3] as ToastAction).run();
        const undo = http.expectOne(`${environment.apiBaseUrl}/api/Settleup/5`);
        if (answered) undo.flush({});
        else undo.error(new ProgressEvent('error'));
        const sent = [...http.match(DASHBOARD), ...http.match(FEED_URL)];
        expect(sent.map(request => request.cancelled)).toEqual([false, false]);
      });
    }

    it('is not asked for after signing out', () => {
      const slow = http.expectOne(FEED_URL);
      const service = TestBed.inject(SplitzService);
      service.onDeleteExpense(5).subscribe();
      const change = http.expectOne(r => r.method === 'DELETE');
      service.clearLocalSession();
      change.flush({});
      service.paymentChanged.next(2);
      expect(slow.cancelled).toBeTrue();
      http.expectNone(FEED_URL);
    });
  });

  describe('Add expense', () => {
    const modal = () => fixture.debugElement.query(By.directive(ExpenseModalComponent))?.componentInstance as ExpenseModalComponent;
    const save = () => all('app-expense-modal button[form]', page)[0] as HTMLButtonElement;

    beforeEach(async () => {
      answer();
      click('Add expense');
      await until(() => (fixture.detectChanges(), !!modal()), 3000); // loaded when it is opened
      http.expectOne(`${GROUP}/1`).flush({ members: [{ memberId: 7, memberName: 'Me' }, { memberId: 8, memberName: 'Bob' }] });
      modal().description = 'Dinner';
      modal().amount = 100;
      fixture.detectChanges();
    });

    it('keeps the form when it cannot be saved, and updates Home once when it is', () => {
      save().click();
      http.expectOne(EXPENSE).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(text(page.querySelector('app-expense-modal [role=alert]'))).toBe('Could not add the expense. Please try again.');
      expect([modal().description, modal().amount, save().disabled]).toEqual(['Dinner', 100, false]);

      save().click();
      fixture.detectChanges();
      save().click();
      http.expectOne(EXPENSE).flush({});
      expect(modal()).withContext('open until it is saved').toBeDefined();
      answer({ ...NORMAL, totalBalance: 3819.5 });
      expect(modal()).toBeUndefined();
      expect(cards()[0]).toContain('₹3,819.50');
    });

    it('is saved once, also when the answer is lost', () => {
      expectSavedOnce(fixture, http, 'app-expense-modal', EXPENSE, 'Add expense', () => (modal().amount = 120));
    });
  });

  it('creates a group once, also when the answer is lost and it is saved again', async () => {
    answer();
    click('New group');
    await until(() => (fixture.detectChanges(), !!page.querySelector('#group-name')), 3000);
    const type = (field: string, value: string) => {
      const input = page.querySelector(field) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    type('#group-name', 'Trip');
    type('#group-email', 'a@example.com');
    expectSavedOnce(fixture, http, 'app-group-modal', CREATE_GROUP, 'Create group', () => type('#group-email', 'b@example.com'));
  });

  describe('layout', () => {
    const LONG = 'Averyveryverylongname '.repeat(4).trim();
    const HUGE = {
      ...NORMAL, userName: LONG, totalBalance: -999999999.99, youOwe: 999999999.99, youAreOwed: 99999999.99,
      oweTo: [{ ...RIYA, name: LONG, amount: 999999999.99 }], owedFrom: [{ ...DEV, name: LONG.replaceAll(' ', ''), amount: 99999999.99 }, { ...MEERA, groups: [{ groupId: 1, groupName: LONG.replaceAll(' ', ''), amount: 1090 }] }],
      groupWiseSummary: [{ ...GOA, groupName: LONG, netBalance: 99999999.99 }, { ...FLAT, groupName: LONG.replaceAll(' ', ''), netBalance: -999999999.99 }]
    };
    const box = (element: Element) => element.getBoundingClientRect();

    it('the green card stays in the page on a small phone', async () => {
      for (const amount of [100000, 9999999.99, 999999999.99]) {
        answer({ ...NORMAL, totalBalance: amount, youAreOwed: amount });
        TestBed.inject(SplitzService).onDeleteExpense(5).subscribe(); // loads the balances again, for the next one
        http.expectOne(r => r.method === 'DELETE').flush({});
        const doc = renderAtWidth(page, 320);
        expect((await doc.fonts.load('700 40px Inter')).length).withContext('another font can be narrower').toBeGreaterThan(0);
        for (const e of doc.querySelectorAll('app-dashboard .bg-hero, app-dashboard .bg-hero *')) expect(box(e).right).withContext(`${amount}`).toBeLessThanOrEqual(300);
        doc.defaultView!.frameElement!.remove();
      }
    });

    it('people are in rows of three as wide as the cards above', () => {
      answer();
      const doc = renderAtWidth(page, 1366);
      const lefts = (selector: string) => [...doc.querySelectorAll(selector)].map(e => Math.round(box(e).left));
      expect(lefts('[aria-labelledby=people-title] li').slice(0, 3)).toEqual(['.bg-hero', '.bg-owe-bg', '.bg-get-bg'].map(card => lefts(`app-dashboard ${card}`)[0]));
      doc.defaultView!.frameElement!.remove();
    });

    for (const width of [320, 360, 412, 1023, 1024, 1140, 1366, 1911]) {
      it(`at ${width} px: every action once, at least 44 px high, and nothing is cut off`, () => {
        for (const data of [NORMAL, HUGE]) {
          answer(data);
          feed(data === HUGE ? FEED.map(row => ({ ...row, expenseName: LONG, groupName: LONG.replaceAll(' ', ''), yourShare: row.yourShare && 999999999.99 })) : FEED);
          TestBed.inject(SplitzService).onDeleteExpense(5).subscribe(); // loads the balances again, for the next one
          http.expectOne(r => r.method === 'DELETE').flush({});
          const doc = renderAtWidth(page, width);
          try {
            const visible = [...doc.querySelectorAll('app-dashboard :is(button, a)')].filter(e => e.getClientRects().length);
            expect(visible.filter(e => text(e) === 'Settle up').length).toBe(1);
            for (const label of ['Remind', 'Got paid']) expect(visible.filter(e => text(e) === label).length).toBe(data.owedFrom.length);
            expect(visible.filter(e => text(e) === 'Add expense').length).withContext('the bottom bar has it on a phone').toBe(width < 1024 ? 0 : 1);
            expect(visible.filter(e => e.matches('a[href^="/group/"]')).length).withContext('the sidebar has them on a desktop').toBe(width < 1024 ? data.groupWiseSummary.length : 0);
            for (const target of visible) expect(box(target).height).withContext(text(target)).toBeGreaterThanOrEqual(44);
            expect(doc.documentElement.scrollWidth).toBeLessThanOrEqual(width);
            for (const name of doc.querySelectorAll('[aria-labelledby=people-title] li p:first-of-type')) expect(box(name).width).withContext('room for the name').toBeGreaterThan(60);
            if (data === HUGE && width === 320) {
              const row = doc.querySelector('[aria-labelledby=people-title] li')!; // the largest amount
              expect(box(row.querySelector('p')!).right).withContext('as wide as the buttons').toBe(box([...row.querySelectorAll('button')].at(-1)!).right);
            }
            for (const e of doc.querySelectorAll('app-dashboard *')) {
              if (getComputedStyle(e).display !== 'inline' && e.clientWidth) expect(e.scrollWidth).withContext(text(e)).toBeLessThanOrEqual(e.clientWidth + 1);
            }
          } finally {
            doc.defaultView!.frameElement!.remove();
          }
        }
      });
    }
  });

  describe('with groups in several currencies', () => {
    const NEW_YORK = { groupId: 4, groupName: 'New York trip', netBalance: -136, currency: 'USD' };
    const BOSTON = { groupId: 5, groupName: 'Boston trip', netBalance: 50, currency: 'USD' };
    const DUBAI = { groupId: 6, groupName: 'Dubai', netBalance: 385, currency: 'AED' };
    const ZURICH = { groupId: 7, groupName: 'Paris', netBalance: 0, currency: 'EUR' };
    const none = { totalBalance: 0, youOwe: 0, youAreOwed: 0, oweTo: [], owedFrom: [] };
    const RUPEES = { currency: 'INR', totalBalance: 5950, youOwe: 0, youAreOwed: 5950, oweTo: [], owedFrom: [DEV] };
    const DOLLARS = { currency: 'USD', totalBalance: -86, youOwe: 86, youAreOwed: 0, owedFrom: [],
      oweTo: [{ ...RIYA, amount: 86, groups: [{ groupId: 4, groupName: 'New York trip', amount: -136 }, { groupId: 5, groupName: 'Boston trip', amount: 50 }] }] };
    const DIRHAM = { currency: 'AED', totalBalance: 385, youOwe: 0, youAreOwed: 385, oweTo: [], owedFrom: [{ ...MEERA, amount: 385, groups: [{ groupId: 6, groupName: 'Dubai', amount: 385 }] }] };
    const MIXED = {
      ...NORMAL, ...RUPEES, groupWiseSummary: [{ ...GOA, currency: 'INR' }, NEW_YORK, BOSTON, DUBAI, ZURICH],
      currencies: [RUPEES, DOLLARS, DIRHAM, { currency: 'EUR', ...none }]
    };
    const choices = () => all('[aria-label=Currency] button').map(b => text(b) + (b.ariaPressed === 'true' ? ' *' : ''));

    it('shows one at a time, first one you owe in, and marks that in the others', () => {
      answer(MIXED);
      expect(choices()).withContext('not EUR: nothing is open there').toEqual(['INR', 'USD *', 'AED']);
      expect(cards()).toEqual(['Overall, you owe $86.00 Across your USD groups', 'You owe $86.00 to 1 person', "You're owed $0.00 by nobody"]);
      expect(rows('People')).toEqual(['R Riya You owe $86.00 across 2 groups Settle up']);
      expect(rows('Groups')).withContext('all of them').toEqual(['Goa trip You get ₹5,950.00', 'New York trip You owe $136.00', 'Boston trip You get $50.00', 'Dubai You get AED 385.00', 'Paris Settled']);

      click('INR');
      expect(choices()).toEqual(['INR *', 'USD you owe', 'AED']);
      expect(cards()[0]).toBe("Overall, you're owed ₹5,950.00 Across your INR groups");
      expect(rows('People')).toEqual(['D Dev Owes you ₹3,810.00 across 2 groups Got paid Remind']);
    });

    it('opens with the one picked last, until nothing is open there', () => {
      localStorage.setItem('homeCurrency', 'INR');
      answer(MIXED);
      click('AED');
      expect(localStorage.getItem('homeCurrency')).toBe('AED');
      TestBed.inject(SplitzService).paymentChanged.next(1);
      answer(MIXED);
      expect(choices()).toEqual(['INR', 'USD you owe', 'AED *']);
      TestBed.inject(SplitzService).paymentChanged.next(6);
      answer({ ...MIXED, groupWiseSummary: [{ ...GOA, currency: 'INR' }, NEW_YORK, BOSTON, { ...DUBAI, netBalance: 0 }], currencies: [RUPEES, DOLLARS, { currency: 'AED', ...none }] });
      expect(choices()).toEqual(['INR', 'USD *']);
    });

    it('has nothing to choose when only one is open, or none', () => {
      answer({ ...MIXED, groupWiseSummary: [{ ...GOA, currency: 'INR', netBalance: 0 }, NEW_YORK, BOSTON], currencies: [{ currency: 'INR', ...none }, DOLLARS] });
      expect(choices()).toEqual([]);
      expect(cards()[0]).toBe('Overall, you owe $86.00 Across all your groups');
      TestBed.inject(SplitzService).paymentChanged.next(4);
      answer({ ...SETTLED, groupWiseSummary: [{ ...NEW_YORK, netBalance: 0 }], currencies: [{ currency: 'USD', ...none }] });
      expect(cards()[0]).toBe("You're all settled $0.00 Across all your groups");
    });

    it('says what else is open with a person, in which direction, and goes there', async () => {
      const owes = (person: { id: number; name: string }, amount: number) => ({ ...person, amount, groups: [] });
      answer({ ...MIXED, currencies: [
        { ...RUPEES, oweTo: [owes(RIYA, 2180.5)], youOwe: 2180.5 },
        { ...DOLLARS, owedFrom: [owes(MEERA, 50)] },
        { ...DIRHAM, owedFrom: [owes(MEERA, 385), owes(RIYA, 99999999.99)] }
      ] });
      click('INR');
      expect(rows('People')).toEqual(['R Riya You owe ₹2,180.50 Also $86.00 in USD Owes you AED 99,999,999.99 Settle up', 'D Dev Owes you ₹3,810.00 across 2 groups Got paid Remind']);
      for (const width of [320, 1024]) {
        const doc = renderAtWidth(page, width);
        for (const e of doc.querySelectorAll('[aria-labelledby=people-title] li, [aria-labelledby=people-title] li *')) {
          if (getComputedStyle(e).display !== 'inline' && e.clientWidth) expect(e.scrollWidth).withContext(`${text(e)} at ${width}px`).toBeLessThanOrEqual(e.clientWidth + 1);
        }
        for (const button of doc.querySelectorAll('[aria-labelledby=people-title] li button')) expect(button.getBoundingClientRect().height).withContext(text(button)).toBeGreaterThanOrEqual(44);
        doc.defaultView!.frameElement!.remove();
      }

      click('Also $86.00 in USD');
      await fixture.whenStable();
      expect(choices()).toEqual(['INR you owe', 'USD *', 'AED']);
      expect(rows('People')).toEqual(['R Riya You owe $86.00 across 2 groups Also ₹2,180.50 in INR Owes you AED 99,999,999.99 Settle up', 'M Meera Owes you $50.00 Also AED 385.00 Got paid Remind']);
      expect(text(document.activeElement)).toBe('Settle up');
      expect(document.activeElement!.getAttribute('aria-describedby')).toBe('person-8');
    });

    it('settles and reminds in the one shown', () => {
      answer(MIXED);
      click('Settle up');
      expect(text(page.querySelector('app-settleup'))).toContain('Settle everything in USD with Riya $86.00');
      form()!.saveAll();
      const sent = http.expectOne(environment.apiBaseUrl + '/api/Settleup/settle-person');
      expect(sent.request.body).toEqual({ paidByUserId: 7, paidToUserId: 8, amount: 86, currency: 'USD' });
      form()!.close.emit();
      fixture.detectChanges();
      click('AED');
      click('Remind');
      expect(http.expectOne(REMIND).request.body).toEqual({ owedUserId: 10, owedToUserId: 7, amount: 385, currency: 'AED' });
    });

    it('starts an expense in a group with the currency shown, not in the last group', async () => {
      localStorage.setItem('lastGroupId', '1');
      answer(MIXED);
      const expenseForm = () => fixture.debugElement.query(By.directive(ExpenseModalComponent))?.componentInstance as ExpenseModalComponent | undefined;
      click('Add expense');
      await until(() => (fixture.detectChanges(), !!expenseForm()), 3000);
      expect(expenseForm()!.groupId).toBe(4);
    });
  });
});

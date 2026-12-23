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
import { SplitzService } from '../services/splitz.service';
import { ToastAction } from '../splitz.model';
import { ExpenseModalComponent } from './expense-modal/expense-modal.component';
import { SettleupComponent } from './settleup/settleup.component';

const { DASHBOARD, REMIND, SETTLEUP, EXPENSE, CREATE_GROUP, GROUP } = Object.fromEntries(
  Object.entries(environment.endpoints).map(([name, path]) => [name, environment.apiBaseUrl + path])) as typeof environment.endpoints;
const GOA = { groupId: 1, groupName: 'Goa trip', netBalance: 5950 };
const FLAT = { groupId: 2, groupName: 'Flat 302', netBalance: -2180.5 };
const LUNCH = { groupId: 3, groupName: 'Office lunches', netBalance: 0 };
const ME = { id: 7, name: 'Ananya Nair' };
const RIYA = { id: 8, name: 'Riya', amount: 2180.5, groups: [{ groupId: 2, groupName: 'Flat 302', amount: -2180.5 }] };
const DEV = { id: 9, name: 'Dev', amount: 3810 };
const MEERA = { id: 10, name: 'Meera', amount: 1090 };
const KABIR = { id: 11, name: 'Kabir', amount: 1050 };
const NORMAL = {
  userId: 7, userName: 'Ananya Nair', totalBalance: 3769.5, youOwe: 2180.5, youAreOwed: 5950,
  oweTo: [RIYA], owedFrom: [KABIR, DEV, MEERA], groupWiseSummary: [GOA, FLAT, LUNCH]
};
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
  const form = () => fixture.debugElement.query(By.directive(SettleupComponent))?.componentInstance as SettleupComponent | undefined;
  const url = () => TestBed.inject(Router).url;

  describe('shows', () => {
    it('the balances, first whom you owe and then by amount, and the groups', () => {
      answer();
      expect(text(home().querySelector('h1'))).toBe('Hi, Ananya');
      expect(cards()).toEqual(["Overall, you're owed ₹3,769.50 Across all your groups", 'You owe ₹2,180.50 to 1 person', "You're owed ₹5,950.00 by 3 people"]);
      expect(rows('People')).toEqual(['R Riya You owe ₹2,180.50 Settle up', 'D Dev Owes you ₹3,810.00 Remind',
        'M Meera Owes you ₹1,090.00 Remind', 'K Kabir Owes you ₹1,050.00 Remind']);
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
      expect(rows('People')).toEqual(['R Riya You owe ₹1,090.00 Settle up', 'M Meera Owes you ₹1,090.00 Remind']);
      expect(text(home())).not.toContain('Nobody owes you');
    });

    it('that everything is settled, without People', () => {
      answer(SETTLED);
      expect(cards()).toEqual(["You're all settled ₹0.00 Across all your groups", 'You owe ₹0.00 All settled', "You're owed ₹0.00 All settled"]);
      expect(section('People')).toBeUndefined();
      expect(text(home())).toContain('Nobody owes you, and you owe nobody.');
      expect(rows('Groups')).toEqual(['Goa trip Settled', 'Flat 302 Settled', 'Office lunches Settled']);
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
      expect(cards()[1]).toBe('You owe ₹0.00 All settled');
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
    const debt = { groupId: 2, groupName: 'Flat 302', amount: 2180.5, from: ME, to: { id: 8, name: 'Riya' } };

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

    it('asks for the group first when there are several, also where that person owes you', () => {
      answer({
        ...NORMAL, oweTo: [{ ...RIYA, groups: [
          { groupId: 1, groupName: 'Goa trip', amount: 19.5 }, { groupId: 2, groupName: 'Flat 302', amount: -2000 }, { groupId: 3, groupName: 'Office lunches', amount: -200 }] }]
      });
      click('Settle up');
      expect(form()!.debts).toEqual([{ ...debt, amount: 2000 }, { ...debt, groupId: 3, groupName: 'Office lunches', amount: 200 },
        { groupId: 1, groupName: 'Goa trip', amount: 19.5, from: { id: 8, name: 'Riya' }, to: ME }]);
      expect(text(page.querySelector('app-settleup'))).toContain('Which group? Flat 302 You owe Riya ₹2,000.00 Office lunches');
      all('app-settleup li button', page)[1].click();
      fixture.detectChanges();
      expect(text(page.querySelector('app-settleup'))).toContain('You pay Riya, in Office lunches');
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
    const press = (name: string) => { all('button', row(name))[0].click(); fixture.detectChanges(); };
    const state = (name: string) => { const [b] = all('button', row(name)) as HTMLButtonElement[]; return [text(b), b.disabled]; };

    it('sends one request, then says Reminded and stays so when the balances are loaded again', () => {
      press('Dev');
      expect(state('Dev')).toEqual(['Sending', false]);
      press('Dev');
      const sent = http.expectOne(REMIND);
      expect(sent.request.body).toEqual({ owedUserId: 9, owedToUserId: 7, amount: 3810 });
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
      expect(show.calls.mostRecent().args[1]).toBe('error');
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
      oweTo: [{ ...RIYA, name: LONG, amount: 999999999.99 }], owedFrom: [{ ...DEV, name: LONG.replaceAll(' ', ''), amount: 99999999.99 }],
      groupWiseSummary: [{ ...GOA, groupName: LONG, netBalance: 99999999.99 }, { ...FLAT, groupName: LONG.replaceAll(' ', ''), netBalance: -999999999.99 }]
    };
    const box = (element: Element) => element.getBoundingClientRect();

    for (const width of [360, 412, 1023, 1024, 1366, 1911]) {
      it(`at ${width} px: every action once, at least 44 px high, and nothing is cut off`, () => {
        for (const data of [NORMAL, HUGE]) {
          answer(data);
          TestBed.inject(SplitzService).onDeleteExpense(5).subscribe(); // loads the balances again, for the next one
          http.expectOne(r => r.method === 'DELETE').flush({});
          const doc = renderAtWidth(page, width);
          try {
            const visible = [...doc.querySelectorAll('app-dashboard :is(button, a)')].filter(e => e.getClientRects().length);
            expect(visible.filter(e => text(e) === 'Settle up').length).toBe(1);
            expect(visible.filter(e => text(e) === 'Add expense').length).withContext('the bottom bar has it on a phone').toBe(width < 1024 ? 0 : 1);
            expect(visible.filter(e => e.matches('a[href^="/group/"]')).length).withContext('the sidebar has them on a desktop').toBe(width < 1024 ? data.groupWiseSummary.length : 0);
            for (const target of visible) expect(box(target).height).withContext(text(target)).toBeGreaterThanOrEqual(44);
            expect(doc.documentElement.scrollWidth).toBeLessThanOrEqual(width);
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
});

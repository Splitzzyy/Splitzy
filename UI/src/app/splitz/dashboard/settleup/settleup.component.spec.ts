import { Component } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { environment } from '../../../../environments/environment';
import { until } from '../../../testing/http-testing';
import { expectSavedOnce } from '../../../testing/save-once';
import { SplitzService } from '../../services/splitz.service';
import { Debt, MemberBalance } from '../../splitz.model';
import { ToastComponent } from '../../toast/toast.component';
import { SettleupComponent } from './settleup.component';

/** Like a page: closes the form with @if, and the toast is outside of it */
@Component({
  imports: [SettleupComponent, ToastComponent],
  template: `
    <button id="opener" (click)="open = true">Settle up</button>
    @if (open) {
      <app-settleup [debt]="debt" [debts]="debts" [group]="group" [members]="members" (changed)="reloads = reloads + 1" (close)="open = false" />
    }
    <app-toast />`
})
class PageComponent {
  open = false;
  debt?: Debt;
  debts: Debt[] = [];
  group?: { groupId: number; groupName: string };
  members: MemberBalance[] = [];
  reloads = 0;
}

const me = { id: 7, name: 'Ananya Nair' }, riya = { id: 8, name: 'Riya' }, dev = { id: 9, name: 'Dev' }, meera = { id: 10, name: 'Meera' };
const debt = (from: Debt['from'], to: Debt['to'], amount: number, groupId = 1, groupName = 'Goa trip'): Debt => ({ groupId, groupName, from, to, amount });
const balance = (person: Debt['from'], amount: number): MemberBalance => ({ userId: person.id, name: person.name, balance: amount });

describe('SettleupComponent', () => {
  const settleUrl = `${environment.apiBaseUrl}${environment.endpoints.SETTLEUP}`;
  const undoUrl = `${environment.apiBaseUrl}/api/Settleup/55`;
  const groupUrl = `${environment.apiBaseUrl}${environment.endpoints.GROUP}/1`;
  let fixture: ComponentFixture<PageComponent>;
  let page: PageComponent;
  let http: HttpTestingController;
  let undone: number[];

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    }).compileComponents();
    localStorage.setItem('userId', '7');
    http = TestBed.inject(HttpTestingController);
    undone = [];
    TestBed.inject(SplitzService).paymentChanged.subscribe(groupId => undone.push(groupId));
    fixture = TestBed.createComponent(PageComponent);
    page = fixture.componentInstance;
    refresh();
  });

  afterEach(() => {
    localStorage.removeItem('userId');
    http.verify();
  });

  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  const element = <T extends HTMLElement>(selector: string) => fixture.nativeElement.querySelector(selector) as T;
  const text = (selector = 'dialog') => element(selector)?.textContent!.replace(/\s+/g, ' ').trim();
  const button = (label: string) => ([...fixture.nativeElement.querySelectorAll('button')] as HTMLButtonElement[])
    .find(b => b.textContent!.trim() === label)!;
  const click = (label: string) => { button(label).click(); refresh(); };
  const field = () => element<HTMLInputElement>('#settle-amount');
  const type = (amount: string) => {
    field().value = amount;
    field().dispatchEvent(new Event('input'));
    refresh();
  };
  const choose = (select: string, person: { id: number }) => {
    const box = element<HTMLSelectElement>(select);
    box.value = `${person.id}`;
    box.dispatchEvent(new Event('change'));
    refresh();
  };
  const options = (select: string) => [...element<HTMLSelectElement>(select).options].map(o => o.text);
  const chosen = (select: string) => element<HTMLSelectElement>(select).selectedOptions[0].text;
  const show = (inputs: Partial<PageComponent>) => {
    Object.assign(page, inputs, { open: true });
    refresh();
  };
  const sent = () => {
    click('Record payment');
    return http.expectOne(settleUrl);
  };
  const refuse = (message: string) => {
    sent().flush(message, { status: 400, statusText: 'Bad Request' });
    refresh();
  };
  const record = (settlementId?: number) => {
    sent().flush({ success: true, message: 'Settlement successful', amount: 1, settlementId });
    refresh();
  };

  for (const [name, from, to, title, line, full, over, less, hint] of [
    ['you pay', me, riya, 'Settle up', 'You pay Riya, in Goa trip', 'This settles everything with Riya', '₹819.50 more than you owe', 'You will still owe ₹180.50',
      "Pay Riya your usual way first. Splitzy records the payment, it doesn't move money."],
    ['they pay you', dev, me, 'Record payment', 'Dev paid you, in Goa trip', 'This settles everything with Dev', '₹819.50 more than Dev owes', 'Dev will still owe ₹180.50',
      'Record what you actually received. It can be part of the amount.'],
    ['two others', dev, meera, 'Record payment', 'Dev paid Meera, in Goa trip', 'This settles everything between them', '₹819.50 more than Dev owes', 'Dev will still owe ₹180.50',
      'Record what Meera actually received. It can be part of the amount.'],
  ] as const) {
    it(`has the texts for: ${name}`, () => {
      show({ debt: debt(from, to, 2180.5) });
      expect(text('dialog h2')).toBe(title);
      expect(text()).toContain(line);
      expect(text()).toContain(hint);
      expect(field().value).toBe('2180.50');
      expect(text('#settle-note')).toBe(full);
      expect(text()).not.toContain('Use the full');

      type('2000');
      expect(text('#settle-note')).toBe(less);
      expect(button('Record payment').disabled).toBeFalse();
      type('3000');
      expect(text('#settle-note')).toBe(over);
      expect(button('Record payment').disabled).toBeTrue();
      click('Use the full ₹2,180.50');
      expect(field().value).toBe('2180.50');
      expect(text('#settle-note')).toBe(full);
    });
  }

  for (const [amount, note] of [
    ['', 'Enter an amount'], ['0', 'Enter an amount'], ['0.00', 'Enter an amount'], ['.', 'Enter an amount'],
    ['10.005', 'Enter only digits, with at most two decimals'], ['-5', 'Enter only digits, with at most two decimals'],
    ['10,50', 'Enter only digits, with at most two decimals'], ['1e2', 'Enter only digits, with at most two decimals'],
    ['2180.51', '₹0.01 more than you owe'],
  ]) {
    it(`refuses "${amount}", also with Enter`, () => {
      show({ debt: debt(me, riya, 2180.5) });
      type(amount);
      expect(text('#settle-note')).toBe(note);
      expect(button('Record payment').disabled).toBeTrue();
      element('form').dispatchEvent(new Event('submit', { cancelable: true }));
      http.expectNone(settleUrl);
    });
  }

  // Amounts whose floating point difference or product has leftovers
  for (const [owed, typed, amount, note] of [
    [2180.5, '0.01', 0.01, 'You will still owe ₹2,180.49'],
    [0.3, '0.1', 0.1, 'You will still owe ₹0.20'],
    [1.1, '1.1', 1.1, 'This settles everything with Riya'],
    [4.35, '4.35', 4.35, 'This settles everything with Riya'],
    [2180.5 - 2000.2, '180.3', 180.3, 'This settles everything with Riya'],
    [99999999.99, '.5', 0.5, 'You will still owe ₹9,99,99,999.49'],
  ] as const) {
    it(`records ${typed} of ${owed}`, () => {
      show({ debt: debt(me, riya, owed) });
      type(typed);
      expect(text('#settle-note')).toBe(note);
      expect(sent().request.body).toEqual({ groupId: 1, paidByUserId: 7, paidToUserId: 8, amount });
    });
  }

  it('records the full debt with one click, tells the page and closes', () => {
    show({ debt: debt(me, riya, 2180.5) });
    click('Record payment');
    expect(text('footer button')).toBe('Recording payment');
    expect(page.reloads).toBe(0);
    http.expectOne(settleUrl).flush({ success: true, settlementId: 55 });
    refresh();
    expect(page.open).toBeFalse();
    expect(page.reloads).toBe(1);
    expect(undone).toEqual([]);
    expect(text('.toast')).toContain('Payment recorded');
  });

  it('is saved once', () => {
    show({ debt: debt(me, riya, 2180.5) });
    expectSavedOnce(fixture, http, 'app-settleup', settleUrl, 'Record payment', () => type('60'));
  });

  it('keeps what was typed after a server error, and a retry has the same key', () => {
    show({ debt: debt(me, riya, 2180.5) });
    type('2000');
    const first = sent();
    first.flush('<html>', { status: 502, statusText: 'Bad Gateway' });
    refresh();
    expect(text('[role=alert]')).toBe("The payment wasn't confirmed. Try again, it won't be recorded twice.");
    expect(field().value).toBe('2000');
    const second = sent();
    expect(second.request.headers.get('Idempotency-Key')).toBe(first.request.headers.get('Idempotency-Key'));
    expect(second.request.body).toEqual(first.request.body);
  });

  describe('Undo', () => {
    beforeEach(() => show({ debt: debt(me, riya, 50) }));

    it('sends one request, also after two quick clicks, and has the page reload', () => {
      record(55);
      const undo = button('Undo');
      undo.click();
      undo.click();
      const request = http.expectOne(undoUrl);
      expect(request.request.method).toBe('DELETE');
      expect(undone).toEqual([]);
      request.flush({ success: true });
      refresh();
      expect(undone).toEqual([1]);
      expect(text('.toast')).toBe('Payment taken back');
    });

    it('works from another page', () => {
      record(55);
      const run = TestBed.inject(SplitzService);
      let action: (() => void) | undefined;
      run.stream.subscribe(toasts => action = toasts.at(-1)?.action?.run).unsubscribe();
      fixture.destroy();
      action!();
      http.expectOne(undoUrl).flush({ success: true });
      expect(undone).toEqual([1]);
    });

    it('shows why it was refused, and reloads too', () => {
      record(55);
      click('Undo');
      http.expectOne(undoUrl).flush('Payment not found', { status: 404, statusText: 'Not Found' });
      refresh();
      expect(text('.toast')).toBe('Payment not found');
      expect(undone).toEqual([1]);
      expect(button('Undo')).toBeUndefined();
    });

    it('is missing with an API that cannot take payments back', () => {
      record(undefined);
      expect(text('.toast')).toBe('Payment recorded');
      expect(button('Undo')).toBeUndefined();
    });

    it('leaves with the person who signs out', () => {
      spyOn(TestBed.inject(Router), 'navigate');
      record(55);
      TestBed.inject(SplitzService).clearLocalSession();
      refresh();
      expect(button('Undo')).toBeUndefined();
    });

    it('does nothing after someone else signed in, e.g. in another tab', () => {
      record(55);
      localStorage.setItem('userId', '8');
      click('Undo');
      expect(http.match(undoUrl).length).toBe(0);
    });

    it('is not offered to someone who signed in before the answer came', () => {
      const request = sent();
      localStorage.setItem('userId', '8');
      request.flush({ success: true, settlementId: 55 });
      refresh();
      expect(element('.toast')).toBeNull();
    });
  });

  it('tells the next page when the answer comes after leaving this one', () => {
    show({ debt: debt(me, riya, 50) });
    const recorded = sent();
    fixture.destroy();
    recorded.flush({ success: true, settlementId: 55 });
    expect(undone).toEqual([1]);
  });

  it('says that a payment failed also after leaving the page', () => {
    const toast = spyOn(TestBed.inject(SplitzService), 'show');
    show({ debt: debt(me, riya, 50) });
    const request = sent();
    fixture.destroy();
    request.flush('Payer does not owe money', { status: 400, statusText: 'Bad Request' });
    expect(toast.calls.mostRecent().args.slice(0, 2)).toEqual(['Payer does not owe money', 'error']);
  });

  describe('a balance changed by someone else', () => {
    const overview = (riyaIsOwed: number, debts?: number) => {
      http.expectOne(groupUrl).flush({
        userSummaries: [balance(me, -riyaIsOwed), balance(riya, riyaIsOwed), balance(dev, 0)],
        debts: debts === undefined ? undefined : debts ? [{ fromUserId: 7, toUserId: 8, amount: debts }] : []
      });
      refresh();
    };
    beforeEach(() => show({ debt: debt(me, riya, 2180.5) }));

    it('fills in the new amount', () => {
      refuse('Maximum allowed settlement is 1500.50');
      expect(button('Recording payment')).withContext('busy until the group is loaded').toBeDefined();
      overview(1500.5, 1500.5);
      expect(text('[role=alert]')).toBe('The balance has changed. You owe ₹1,500.50 now.');
      expect(field().value).toBe('1500.50');
      expect(text('#settle-note')).toBe('This settles everything with Riya');
      expect(page.reloads).toBe(1);
      expect(sent().request.body.amount).toBe(1500.5);
    });

    it('keeps an amount the person typed, with the new maximum', () => {
      type('2000');
      refuse('Maximum allowed settlement is 1500');
      overview(1500); // an API without debts
      expect(field().value).toBe('2000');
      expect(text('#settle-note')).toBe('₹500.00 more than you owe');
      click('Use the full ₹1,500.00');
      expect(sent().request.body.amount).toBe(1500);
    });

    it('says that nothing is owed any more', async () => {
      refuse('Payer does not owe money');
      overview(0, 0);
      expect(text('[role=alert]')).toBe('The balance has changed. You owe Riya nothing now.');
      expect(field()).toBeNull();
      expect(button('Change people')).toBeUndefined();
      expect(button('Record payment')).toBeUndefined();
      await until(() => document.activeElement === button('Close')); // the focused control is gone
    });

    it('still takes a payment the API allows when the group settles in another way now', () => {
      refuse('Maximum allowed settlement is 100');
      overview(100, 0);
      expect(field().value).toBe('100.00');
      expect(button('Record payment').disabled).toBeFalse();
    });

    it('shows any other refusal as it is', () => {
      refuse('Users do not belong to the group');
      overview(2180.5, 2180.5);
      expect(text('[role=alert]')).toBe('Users do not belong to the group');
      expect(page.reloads).toBe(0);
    });

    it('shows the refusal when the group cannot be loaded', () => {
      refuse('Maximum allowed settlement is 1500');
      http.expectOne(groupUrl).error(new ProgressEvent('error'));
      refresh();
      expect(text('[role=alert]')).toBe('Maximum allowed settlement is 1500');
      expect(field().value).toBe('2180.50');
      expect(button('Record payment').disabled).toBeFalse();
    });
  });

  describe('several groups', () => {
    const debts = [debt(me, riya, 880.5, 1, 'Goa trip'), debt(me, riya, 1300, 2, 'Flat 302')];

    it('asks which one first', async () => {
      show({ debts });
      expect(text()).toContain('Which group?');
      expect(text()).toContain('Goa trip You owe Riya ₹880.50');
      expect(field()).toBeNull();
      const row = [...fixture.nativeElement.querySelectorAll('li button')].find(b => b.textContent.includes('Flat 302'));
      row.click();
      refresh();
      expect(text()).toContain('You pay Riya, in Flat 302');
      expect(field().value).toBe('1300.00');
      await until(() => document.activeElement === element('form [tabindex]')); // so the next Tab goes to the form
      expect(sent().request.body).toEqual({ groupId: 2, paidByUserId: 7, paidToUserId: 8, amount: 1300 });
    });

    it('does not ask when there is only one', () => {
      show({ debts: debts.slice(1) });
      expect(text()).toContain('You pay Riya, in Flat 302');
    });
  });

  describe('Change people', () => {
    const members = [balance(me, -100), balance(riya, 60), balance(dev, -20), balance(meera, 60)];

    it('offers who owes and who is owed, and never more than the API allows', () => {
      show({ debt: debt(me, riya, 60), members });
      click('Change people');
      expect(options('#settle-from')).toEqual(['You', 'Dev']);
      expect(options('#settle-to')).toEqual(['Riya', 'Meera']);
      expect([chosen('#settle-from'), chosen('#settle-to')]).toEqual(['You', 'Riya']);

      choose('#settle-to', meera);
      expect(text()).toContain('You pay Meera, in Goa trip');
      expect(field().value).toBe('60.00');
      expect(text('#settle-note')).toBe('This settles everything with Meera');
      // You owe 100 altogether, so "you owe" would be wrong here
      type('80');
      expect(text('#settle-note')).toBe('₹20.00 more than Meera is owed');
      type('50');
      expect(text('#settle-note')).toBe('Meera will still be owed ₹10.00');

      choose('#settle-from', dev);
      expect(text('dialog h2')).toBe('Record payment');
      expect(text()).toContain('Dev paid Meera, in Goa trip');
      expect(field().value).toBe('20.00');
      type('5');
      expect(text('#settle-note')).toBe('Dev will still owe ₹15.00');
      expect(sent().request.body).toEqual({ groupId: 1, paidByUserId: 9, paidToUserId: 10, amount: 5 });
    });

    it('loads the people when the page has none', () => {
      show({ debt: debt(me, riya, 60) });
      click('Change people');
      expect(button('Loading people').disabled).toBeTrue();
      expect(button('Record payment').disabled).toBeTrue();
      http.expectOne(groupUrl).flush({ userSummaries: members });
      refresh();
      expect(options('#settle-to')).toEqual(['Riya', 'Meera']);
    });

    it('can be tried again when they cannot be loaded', () => {
      show({ debt: debt(me, riya, 60) });
      click('Change people');
      http.expectOne(groupUrl).error(new ProgressEvent('error'));
      refresh();
      expect(text('[role=alert]')).toBe("The people of this group can't be loaded. Please try again.");
      expect(button('Record payment').disabled).toBeFalse();
      click('Change people');
      http.expectOne(groupUrl);
    });

    it('is where the form starts with an API without debts', () => {
      show({ group: { groupId: 1, groupName: 'Goa trip' }, members });
      expect([chosen('#settle-from'), chosen('#settle-to')]).toEqual(['You', 'Riya']);
      expect(field().value).toBe('60.00');
    });

    it('fills in that you were paid when you are owed', () => {
      show({ group: { groupId: 1, groupName: 'Goa trip' }, members: [balance(riya, 10), balance(dev, -40), balance(me, 30)] });
      expect(text()).toContain('Dev paid you, in Goa trip');
      expect(field().value).toBe('30.00');
      type('10');
      expect(text('#settle-note')).toBe('You will still be owed ₹20.00');
    });

    it('says so when nobody owes anything', () => {
      show({ group: { groupId: 1, groupName: 'Goa trip' }, members: [balance(me, 0), balance(riya, 0)] });
      expect(text('[role=alert]')).toBe('Nobody owes anything in this group.');
      expect(button('Close')).toBeDefined();
    });
  });

  it('shows names as text', () => {
    show({ debt: debt(me, { id: 8, name: '<b>Bob</b>' }, 60, 1, '<i>Trip</i>') });
    expect(text()).toContain('You pay <b>Bob</b>, in <i>Trip</i>');
    expect(fixture.nativeElement.querySelector('dialog b, dialog i')).toBeNull();
  });
});

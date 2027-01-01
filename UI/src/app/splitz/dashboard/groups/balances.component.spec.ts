import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { environment } from '../../../../environments/environment';
import { SplitzService } from '../../services/splitz.service';
import { BalancesComponent } from './balances.component';
import { GroupDebt, GroupOverview } from './group-overview';

describe('BalancesComponent', () => {
  const REMIND = `${environment.apiBaseUrl}${environment.endpoints.REMIND}`;
  const NAMES: Record<number, string> = { 7: 'Ananya', 8: 'Dev', 9: 'Meera', 10: 'Riya' };
  const debt = (fromUserId: number, toUserId: number, amount: number): GroupDebt =>
    ({ fromUserId, fromName: NAMES[fromUserId], toUserId, toName: NAMES[toUserId], amount });
  let fixture: ComponentFixture<BalancesComponent>;
  let page: HTMLElement;
  let http: HttpTestingController;
  let show: jasmine.Spy;
  let paid: (GroupDebt | null)[];

  const render = (debts?: GroupDebt[], balances: number[] = [], currency = 'INR') => {
    fixture.componentRef.setInput('me', 7);
    fixture.componentRef.setInput('overview', {
      currency, debts, userSummaries: balances.map((balance, i) => ({ userId: 7 + i, name: NAMES[7 + i], balance }))
    } as GroupOverview);
    fixture.detectChanges();
  };
  const text = (element: Element) => element.textContent!.trim().replace(/\s+/g, ' ');
  const lines = () => [...page.querySelectorAll('li')].map(text);
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => text(b) === label)!;
  const press = (label: string) => { button(label).click(); fixture.detectChanges(); };

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    fixture = TestBed.createComponent(BalancesComponent);
    page = fixture.nativeElement;
    http = TestBed.inject(HttpTestingController);
    show = spyOn(TestBed.inject(SplitzService), 'show');
    paid = [];
    fixture.componentInstance.pay.subscribe(value => paid.push(value));
  });
  afterEach(() => http.verify());

  it('shows what you owe first, then what you get, then debts between others, each with its button', () => {
    const [others, get, owe] = [debt(8, 9, 1), debt(9, 7, 2.5), debt(7, 10, 2180.5)];
    render([others, get, owe]);
    expect(lines()).toEqual(['RYou pay Riya₹2,180.50Settle up', 'MMeera pays you₹2.50Got paidRemind', 'DDev pays Meera₹1.00Record payment']);
    ['Settle up', 'Got paid', 'Record payment'].forEach(press);
    expect(paid).toEqual([owe, get, others]);
  });

  it('does not promise the fewest payments: ExpenseSimplifier gives few, not always the fewest', () => {
    render([debt(7, 10, 1)]);
    expect(text(page.querySelector('p')!)).toBe('These payments settle everyone.');
  });

  it('colors only your own money: red for what you owe, green for what you get', () => {
    render([debt(7, 10, 1), debt(9, 7, 2), debt(8, 9, 3)]);
    const color = (amount: string) => [...page.querySelectorAll('span.tabular-nums')].find(e => text(e) === amount)!.className.match(/text-\w+/)?.[0];
    expect(['₹1.00', '₹2.00', '₹3.00'].map(color)).toEqual(['text-owe', 'text-get', undefined]);
  });

  it('names the debt for each button', () => {
    render([debt(9, 7, 2)]);
    expect(text(page.querySelector('#' + button('Got paid').getAttribute('aria-describedby'))!)).toBe('MMeera pays you₹2.00');
  });

  for (const [name, debts] of [['', []], [', older API', undefined]] as const) {
    it(`settled${name}`, () => {
      render(debts && [...debts], [0, 0]);
      expect(text(page)).toBe('Nobody owes anything in this group.');
    });
  }

  it("older API without debts: everyone's balance, and Settle up to choose the people", () => {
    render(undefined, [-10, 0, 30, -20]);
    expect(lines()).toEqual(['AYouYou owe₹10.00', 'DDevSettled', 'MMeeraGets₹30.00', 'RRiyaOwes₹20.00']);
    press('Settle up');
    expect(paid).toEqual([null]);
  });

  describe('Remind', () => {
    beforeEach(() => render([debt(9, 7, 100)]));
    const answer = (send: (request: ReturnType<HttpTestingController['expectOne']>) => void) => {
      press('Remind');
      page.querySelector<HTMLButtonElement>('button[aria-busy=true]')!.click(); // a second click while it is sent
      const request = http.expectOne(REMIND);
      expect(request.request.body).toEqual({ owedUserId: 9, owedToUserId: 7, amount: 100, currency: 'INR' });
      send(request);
      fixture.detectChanges();
    };

    it('sends it once and shows the amount from the answer', () => {
      answer(request => request.flush({ success: true, message: 'Reminder sent', amount: 4321.5 }));
      expect(show.calls.allArgs()).toEqual([['Reminder sent to Meera for ₹4,321.50', 'success', 4000]]);
      expect(button('Reminded').disabled).toBeTrue();
    });

    it("refused: shows the server's reason", () => {
      answer(request => request.flush({ success: false, message: 'You already reminded this person in the last 24 hours' }, { status: 400, statusText: 'No' }));
      expect(show.calls.allArgs()).toEqual([['You already reminded this person in the last 24 hours', 'error']]);
      expect(button('Remind').disabled).toBeFalse();
    });

    it('offline: says so and can be tried again', () => {
      answer(request => request.error(new ProgressEvent('error')));
      expect(show.calls.allArgs()).toEqual([["The reminder wasn't sent. Please try again.", 'error']]);
      answer(request => request.flush({ success: true }));
      expect(show.calls.mostRecent().args[0]).toBe('Reminder sent to Meera');
    });
  });

  it('uses the currency of the group, also in the reminder', () => {
    render([debt(9, 7, 20)], [], 'USD');
    expect(lines()[0]).toContain('$20.00');
    press('Remind');
    const request = http.expectOne(REMIND);
    expect(request.request.body.currency).toBe('USD');
    request.flush({ success: true, amount: 20 });
    expect(show.calls.mostRecent().args[0]).toBe('Reminder sent to Meera for $20.00');
  });
});

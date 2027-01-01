import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { environment } from '../../../../environments/environment';
import { until } from '../../../testing/http-testing';
import { ExpenseCategory } from '../../splitz.model';
import { ExpenseModalComponent } from './expense-modal.component';
import { renderAtWidth } from '../../../testing/render-at-width';

// The form as a person uses it (#265)
describe('ExpenseModalComponent form', () => {
  let fixture: ComponentFixture<ExpenseModalComponent>;
  let http: HttpTestingController;
  let sent: any[];

  const ANN = 1, BOB = 2, CID = 3;
  const people = (...ids: number[]) => ids.map(id => ({ memberId: id, memberName: ['', 'Ann Rao', 'Bob', 'Cid', 'Dev', 'Eva'][id] }));
  const GROUPS = [{ groupId: 10, groupName: 'Goa trip' }, { groupId: 20, groupName: 'Flat 302' }, { groupId: 30, groupName: 'Office' }];
  const page = () => fixture.nativeElement as HTMLElement;

  async function refresh() {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
    await fixture.whenStable(); // ngModel writes into the fields a moment later
    fixture.detectChanges();
  }

  async function open(inputs: Partial<ExpenseModalComponent> = {}, multiplePayers = true) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ExpenseModalComponent);
    Object.entries({ groupId: 10, members: people(ANN, BOB, CID), currentUserId: ANN, addOrEdit: 'Add', ...inputs })
      .forEach(([name, value]) => fixture.componentRef.setInput(name, value));
    sent = [];
    fixture.componentInstance.save.subscribe(({ idempotencyKey, ...expense }) => sent.push(expense));
    fixture.componentInstance.edit.subscribe(expense => sent.push(expense));
    fixture.detectChanges();
    http.expectOne(r => r.url.endsWith('/capabilities')).flush({ multiplePayers });
    await refresh();
  }

  async function edit(expense: { amount: number; splits: Record<number, number>; payments?: Record<number, number> }, multiplePayers = true) {
    await open({ addOrEdit: 'Edit', expenseId: 5 }, multiplePayers);
    const list = (amounts: Record<number, number>) => Object.entries(amounts).map(([id, amount]) => ({ userId: +id, amount }));
    const payments = list(expense.payments ?? { [BOB]: expense.amount });
    expenseRequest().flush({ success: true, data: {
      expenseId: 5, name: 'Dinner', amount: expense.amount, category: ExpenseCategory.Food, paidBy: { userId: payments[0].userId },
      payments, splits: list(expense.splits)
    } });
    await refresh();
  }

  const groupRequest = (id: number) => http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.GROUP}/${id}`);
  const expenseRequest = () => http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.GET_EXPENSE_DETAILS}/5`);
  const text = (selector: string) => page().querySelector(selector)?.textContent!.replace(/\s+/g, ' ').trim();
  const footer = () => text('[footer] p');
  const notes = () => [...page().querySelectorAll('form p')].map(p => p.textContent!.trim());
  const saveButton = () => page().querySelector<HTMLButtonElement>('button[form]')!;
  const field = (label: string) => page().querySelector<HTMLInputElement>(`[aria-label="${label}"]`)!;
  /** Without the letter of the picture before the name */
  const label = (element: Element) => element.lastChild!.textContent!.trim();
  const button = (name: string) => [...page().querySelectorAll('button')].find(b => label(b) === name)!;
  const pressed = () => [...page().querySelectorAll('form [aria-pressed=true]')].map(label);
  const splitRows = () => [...page().querySelectorAll('[aria-labelledby=expense-split] label')].map(l => l.textContent!.replace(/\s+/g, ' ').trim());
  const shares = () => [...page().querySelectorAll('[aria-labelledby=expense-split] app-avatar')].map(a => a.closest('div')!.lastElementChild!.textContent!.trim());

  async function type(input: string | HTMLInputElement, value: string) {
    const element = typeof input === 'string' ? page().querySelector<HTMLInputElement>(input)! : input;
    element.value = value;
    element.dispatchEvent(new Event('input'));
    await refresh();
  }
  const typeAmount = (value: string) => type('#expense-amount', value);
  const typeName = (value: string) => type('#expense-name', value);

  async function click(element: string | HTMLElement) {
    (typeof element === 'string' ? button(element) : element).click();
    await refresh();
  }

  async function choose(selector: string, option: string) {
    const select = page().querySelector<HTMLSelectElement>(selector)!;
    select.selectedIndex = [...select.options].findIndex(o => o.text.trim() === option);
    expect(select.selectedIndex).withContext(option).toBeGreaterThanOrEqual(0);
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  beforeEach(() => ['lastGroupId', 'userId'].forEach(key => localStorage.removeItem(key)));
  afterEach(() => {
    http.verify();
    ['lastGroupId', 'userId'].forEach(key => localStorage.removeItem(key));
  });

  it('from inside a group needs only an amount and a text; you paid, and everyone shares it', async () => {
    localStorage.setItem('userId', String(ANN));
    await open({ currentUserId: undefined }); // the group page doesn't pass it
    expect(document.activeElement).toBe(page().querySelector('#expense-amount'));

    await typeAmount('100');
    await typeName('Dinner');
    expect(shares()).toEqual(['₹33.34', '₹33.33', '₹33.33']);
    await click('Add expense');

    expect(sent).toEqual([{
      groupId: 10, amount: 100, name: 'Dinner', paidByUserId: ANN, payments: [{ userId: ANN, amount: 100 }], category: ExpenseCategory.Food,
      splitDetails: [{ userId: ANN, amount: 33.34 }, { userId: BOB, amount: 33.33 }, { userId: CID, amount: 33.33 }]
    }]);
  });

  it('says what is missing, then what it means for you', async () => {
    await open();
    expect([footer(), saveButton().disabled]).toEqual(['', true]);
    expect(saveButton().disabled).toBeTrue();
    await typeAmount('0.001');
    expect([footer(), saveButton().disabled]).toEqual(['', true]);
    await typeAmount('100000000');
    expect(footer()).toBe('The most you can enter is ₹9,99,99,999.99');
    await typeAmount('1680');
    expect([footer(), saveButton().disabled]).toEqual(['', true]);
    await typeName('  ');
    expect([footer(), saveButton().disabled]).toEqual(['', true]);
    await typeName('Beach lunch');
    expect(footer()).toBe('You get back ₹1,120.00');
    expect(saveButton().disabled).toBeFalse();

    await click('Bob');
    expect(footer()).toBe('You owe ₹560.00');
    await click(checkbox('Ann Rao'));
    expect(footer()).toBe('No change for you');
    await click(everyone());
    await click(everyone());
    expect(footer()).toBe('Pick who shares it');
    expect(saveButton().disabled).toBeTrue();
  });

  /** The checkbox of a person, by their real name: the avatar hides it from the label */
  const checkbox = (name: string) => page().querySelectorAll<HTMLInputElement>('[aria-labelledby=expense-split] input[type=checkbox]')[
    1 + fixture.componentInstance.splitMembers.findIndex(m => m.name === name)];
  const everyone = () => page().querySelector<HTMLInputElement>('[aria-labelledby=expense-split] input[type=checkbox]')!;

  it('selects everyone or nobody at once', async () => {
    await open();
    expect(everyone().checked).toBeTrue();
    await click(checkbox('Bob'));
    expect(everyone().checked).toBeFalse();
    expect(everyone().indeterminate).toBeTrue();
    await click(everyone());
    expect(fixture.componentInstance.splitMembers.every(m => m.isSelected)).toBeTrue();
    await click(everyone());
    expect(fixture.componentInstance.splitMembers.some(m => m.isSelected)).toBeFalse();
    expect(everyone().indeterminate).toBeFalse();
  });

  it('by amount: too little, too much, exact', async () => {
    await open();
    await typeAmount('1680');
    await typeName('Lunch');
    await click('By amount');
    expect(notes()).toEqual(['Shares match the total']);

    await type(field('You share'), '0');
    await type(field('Bob share'), '1000');
    await type(field('Cid share'), '0');
    expect(notes()).toEqual(['₹680.00 left to assign']);
    expect(footer()).toBe('Shares must match the total');
    expect(saveButton().disabled).toBeTrue();

    await type(field('Cid share'), '700');
    expect(notes()).toEqual(['₹20.00 over the total']);
    expect(saveButton().disabled).toBeTrue();

    await type(field('Cid share'), '680');
    expect(notes()).toEqual(['Shares match the total']);
    await click('Add expense');
    expect(sent[0].splitDetails).toEqual([{ userId: ANN, amount: 0 }, { userId: BOB, amount: 1000 }, { userId: CID, amount: 680 }]);
  });

  it('by amount: an empty or negative share counts as nothing', async () => {
    await open();
    await typeAmount('100');
    await click('By amount');
    await type(field('Bob share'), '');
    await type(field('Cid share'), '-5');
    expect(notes()).toEqual(['₹66.66 left to assign']);
  });

  it('several people: one left empty, a wrong sum, and back to one payer', async () => {
    await open();
    await typeAmount('1000');
    await typeName('Dinner');
    await click('Several people');
    expect(pressed()).toEqual(['Several people', 'Equally']);
    expect(notes()).toEqual(['Payments match the total']);

    await type(field('You paid'), '600');
    await type(field('Cid paid'), '');
    await type(field('Bob paid'), '200');
    expect(notes()).toEqual(['₹200.00 left to assign']);
    expect(footer()).toBe('Payments must match the total');
    await click('Several people'); // again: keeps the amounts
    await type(field('Bob paid'), '500');
    expect(notes()).toEqual(['₹100.00 over the total']);
    expect(saveButton().disabled).toBeTrue();

    await type(field('Bob paid'), '400');
    expect(footer()).toBe('You get back ₹266.66');
    await click('Add expense');
    expect(sent[0].payments).toEqual([{ userId: ANN, amount: 600 }, { userId: BOB, amount: 400 }]);

    await click('Cid');
    expect(field('You paid')).toBeNull();
    await click('Add expense');
    expect(sent[1].payments).toEqual([{ userId: CID, amount: 1000 }]);
    expect(sent[1].paidByUserId).toBe(CID);
  });

  it('an older API: several people are not offered', async () => {
    await open({}, false);
    expect(button('Several people')).toBeUndefined();
  });

  describe('editing', () => {
    it('shows your share, keeps an uneven split, and asks to assign a changed total', async () => {
      await edit({ amount: 500, splits: { [ANN]: 120, [BOB]: 380 } });
      expect(pressed()).toEqual(['Bob', 'By amount']);
      expect(footer()).toBe('Your share ₹120.00');
      expect(saveButton().textContent!.trim()).toBe('Save changes');

      await typeAmount('600');
      expect([field('You share').value, field('Bob share').value]).toEqual(['120', '380']);
      expect(notes()).toEqual(['₹100.00 left to assign']);
      expect(saveButton().disabled).toBeTrue();

      await click(checkbox('Cid'));
      await type(field('Cid share'), '100');
      await click('Save changes');
      expect(sent).toEqual([{
        expenseId: 5, groupId: 10, amount: 600, name: 'Dinner', paidByUserId: BOB, payments: [{ userId: BOB, amount: 600 }],
        category: ExpenseCategory.Food, splitDetails: [{ userId: ANN, amount: 120 }, { userId: BOB, amount: 380 }, { userId: CID, amount: 100 }]
      }]);
    });

    it('fills in several payers, also when the API does not say that it supports them', async () => {
      await edit({ amount: 900, splits: { [ANN]: 300, [BOB]: 300, [CID]: 300 }, payments: { [ANN]: 500, [CID]: 400 } }, false);
      expect(pressed()).toEqual(['Several people', 'Equally']);
      expect([field('You paid').value, field('Bob paid').value, field('Cid paid').value]).toEqual(['500', '0', '400']);
      expect(footer()).toBe('You get back ₹200.00');
    });

    it('cannot be saved before the expense is there, and shows why it could not be loaded', async () => {
      await open({ addOrEdit: 'Edit', expenseId: 5, groups: GROUPS });
      expect(footer()).toBe('Loading the expense');
      expect(page().querySelector('#expense-amount')).toBeNull();
      expenseRequest().flush({ message: 'Expense not found' }, { status: 404, statusText: 'Not Found' });
      await refresh();
      expect(text('[role=alert]')).toBe('Expense not found');
      expect(saveButton().disabled).toBeTrue();

      await click('Try again');
      expenseRequest().flush({ success: false, message: 'Not now' });
      await refresh();
      expect(text('[role=alert]')).toBe('Not now');

      await click('Try again');
      expenseRequest().flush({ success: true, data: { expenseId: 5, name: 'Tea', amount: 30, category: 0, paidBy: { userId: ANN }, splits: [{ userId: BOB, amount: 30 }] } });
      await refresh();
      expect(footer()).toBe('You get back ₹30.00');
      expect(page().querySelector<HTMLSelectElement>('#expense-group')!.disabled).toBeTrue();
    });
  });

  describe('category', () => {
    const category = () => page().querySelector<HTMLSelectElement>('[aria-label=Category]')!.selectedOptions[0].text;

    it('is guessed from the text until a person picks one', async () => {
      await open();
      await typeName('Dinner');
      await until(() => fixture.componentInstance.selectedCategory === ExpenseCategory.Food, 1000);
      await refresh();
      expect(category()).toBe('Food');

      await choose('[aria-label=Category]', 'Travel');
      await typeName('');
      await typeName('Petrol');
      await new Promise(resolve => setTimeout(resolve, 350));
      expect(category()).toBe('Travel');
    });

    it('of a stored expense stays while the text is changed', async () => {
      await edit({ amount: 100, splits: { [ANN]: 100 } });
      await typeName('Petrol');
      await new Promise(resolve => setTimeout(resolve, 350));
      expect(category()).toBe('Food');
    });
  });

  describe('group', () => {
    const chosen = () => page().querySelector<HTMLSelectElement>('#expense-group')!.selectedOptions[0].text;

    it('is the first one, and its people are loaded', async () => {
      await open({ groupId: undefined, members: [], groups: GROUPS });
      expect(chosen()).toBe('Goa trip');
      expect(footer()).toBe('Loading the people');
      expect(document.activeElement).toBe(page().querySelector('#expense-amount'));
      groupRequest(10).flush({ members: people(ANN, BOB) });
      await refresh();
      expect(splitRows()).toEqual(['Everyone', 'AYou', 'BBob']);
      expect(pressed()).toEqual(['You', 'Equally']);
    });

    it('is the one used last in this browser, if you are still in it', async () => {
      localStorage.setItem('lastGroupId', '20');
      await open({ groupId: undefined, members: [], groups: GROUPS });
      expect(chosen()).toBe('Flat 302');
      groupRequest(20).flush({ members: people(ANN, BOB) });
      fixture.destroy();
      TestBed.resetTestingModule();

      localStorage.setItem('lastGroupId', '99');
      await open({ groupId: undefined, members: [], groups: GROUPS });
      groupRequest(10).flush({ members: people(ANN, BOB) });
      await refresh();
      await choose('#expense-group', 'Office');
      groupRequest(30).flush({ members: people(ANN, CID) });
      await refresh();
      await typeAmount('10');
      await typeName('Tea');
      expect(localStorage.getItem('lastGroupId')).toBe('99');
      await click('Add expense');
      expect(localStorage.getItem('lastGroupId')).toBe('30');
    });

    it('changed while something is typed: keeps amount and text, and replaces the people', async () => {
      await open({ groups: GROUPS });
      await typeAmount('90');
      await typeName('Dinner');
      await click('Several people');
      await click('By amount');
      await type(field('Bob share'), '50');

      await choose('#expense-group', 'Flat 302');
      expect(saveButton().disabled).toBeTrue();
      expect(page().querySelector('[aria-labelledby=expense-split]')).toBeNull();
      groupRequest(20).flush({ members: people(ANN, 4) });
      await refresh();

      expect(page().querySelector<HTMLInputElement>('#expense-amount')!.value).toBe('90');
      expect(page().querySelector<HTMLInputElement>('#expense-name')!.value).toBe('Dinner');
      expect(pressed()).toEqual(['You', 'By amount']);
      await click('Add expense');
      expect(sent).toEqual([{
        groupId: 20, amount: 90, name: 'Dinner', paidByUserId: ANN, payments: [{ userId: ANN, amount: 90 }], category: ExpenseCategory.Food,
        splitDetails: [{ userId: ANN, amount: 45 }, { userId: 4, amount: 45 }]
      }]);
    });

    it('changed twice while loading: the last choice wins', async () => {
      await open({ groups: GROUPS });
      await typeAmount('90');
      await typeName('Dinner');
      await choose('#expense-group', 'Flat 302');
      const flat = groupRequest(20);
      await choose('#expense-group', 'Office');
      const office = groupRequest(30);
      expect(flat.cancelled).toBeTrue();
      office.flush({ members: people(ANN, 5) });
      await refresh();

      expect(chosen()).toBe('Office');
      await click('Add expense');
      expect(sent[0].groupId).toBe(30);
      expect(sent[0].splitDetails.map((s: any) => s.userId)).toEqual([ANN, 5]);
    });

    it('that cannot be loaded says why and can be tried again', async () => {
      await open({ groups: GROUPS });
      await typeAmount('90');
      await choose('#expense-group', 'Flat 302');
      groupRequest(20).flush('You are not a member of this group.', { status: 403, statusText: 'Forbidden' });
      await refresh();
      expect(text('[role=alert]')).toBe('You are not a member of this group.');
      expect(footer()).toBe("Couldn't load the people");
      expect(saveButton().disabled).toBeTrue();
      await click('Try again');
      groupRequest(20).flush({ members: people(ANN) });
      await refresh();
      expect([footer(), saveButton().disabled]).toEqual(['', true]);
    });

    it('is chosen as soon as the groups arrive, and without any the form says so', async () => {
      await open({ groupId: undefined, members: [] });
      expect(footer()).toBe('Choose a group');
      expect(notes()).toEqual(["You aren't in a group yet. Create one first, then add the expense."]);
      fixture.componentRef.setInput('groups', GROUPS);
      await refresh();
      groupRequest(10).flush({ members: people(ANN) });
      fixture.componentRef.setInput('groups', [...GROUPS]); // e.g. reloaded: the choice stays
      await refresh();
      expect(chosen()).toBe('Goa trip');
    });

    it('given without its name: no group to choose, and nothing is loaded', async () => {
      await open();
      expect(page().querySelector('#expense-group')).toBeNull();
      expect(splitRows().length).toBe(4);
    });
  });

  it('marks members without an account as pending, and shows names as text', async () => {
    await open({ members: [...people(ANN), { memberId: 2, memberName: '<b>new@x.in</b>', isRegistered: false }, { memberId: 3, memberName: 'Cid', isRegistered: true }] });
    expect(splitRows()).toEqual(['Everyone', 'AYou', '<<b>new@x.in</b> Pending', 'CCid']);
  });

  it('scrolling over the amount leaves the field, so it does not change', async () => {
    await open();
    const amount = page().querySelector<HTMLInputElement>('#expense-amount')!;
    expect(document.activeElement).toBe(amount);
    amount.dispatchEvent(new WheelEvent('wheel', { bubbles: true }));
    expect(document.activeElement).not.toBe(amount);
  });

  it('is saved with Enter, and closed by the close button', async () => {
    await open();
    let closed = 0;
    fixture.componentInstance.close.subscribe(() => closed++);
    await typeAmount('10');
    await typeName('Tea');
    page().querySelector('form')!.requestSubmit();
    expect(sent.length).toBe(1);
    expect(sent[0].category).withContext('guessed although it was saved right away').toBe(ExpenseCategory.Food);

    field('Close').click();
    await until(() => closed === 1);
  });

  it('shows the icon of the category', async () => {
    await open();
    const icon = () => page().querySelector('[aria-label=Category]')!.previousElementSibling!.innerHTML;
    const before = icon();
    await typeName('Dinner');
    expect(icon()).not.toBe(before);
  });

  for (const currency of ['INR', 'AED']) {
    it(`fits the largest amount in ${currency} and long names on every width, with who shares it on the right from 1024px`, async () => {
      const long = 'Venkatanarasimharajuvaripeta'.repeat(3);
      const members = [ANN, BOB, CID].map(memberId => ({ memberId, memberName: long, isRegistered: memberId !== CID }));
      await open({ groupId: undefined, groups: [{ groupId: 10, groupName: long, currency }] });
      groupRequest(10).flush({ members });
      await refresh();
      await typeAmount('99999999.99');
      await click('By amount');
      await click('Several people');
      for (const width of [320, 360, 1024, 1920]) {
        const copy = renderAtWidth(page().querySelector('dialog')!, width);
        const dialog = copy.querySelector('dialog')!;
        dialog.close();
        dialog.showModal();
        const amount = copy.querySelector<HTMLInputElement>('#expense-amount')!;
        amount.value = '99999999.99';
        expect(amount.scrollWidth).withContext(`the amount at ${width}px`).toBeLessThanOrEqual(amount.clientWidth + 1);
        expect([...dialog.querySelectorAll('*')].filter(e => e.scrollWidth > e.clientWidth + 1 && e.clientWidth && !e.matches('input, .sr-only')).map(e => e.outerHTML.slice(0, 90)))
          .withContext(`cut off at ${width}px`).toEqual([]);
        const [paid, split] = ['expense-payer', 'expense-split'].map(id => copy.querySelector(`[aria-labelledby=${id}]`)!.getBoundingClientRect());
        expect(split.left > paid.right).withContext(`${width}px`).toBe(width >= 1024);
        copy.defaultView!.frameElement!.remove();
      }
    });
  }

  for (const [amount, payer, share] of [['99999999.99', '', ''], ['1' + '0'.repeat(30), '', ''], ['500', '1' + '0'.repeat(30), '1' + '0'.repeat(30)]]) {
    it(`keeps names readable on a phone with the amount ${amount}${share && ' and a far larger share'}`, async () => {
      await open({ members: [{ memberId: ANN, memberName: 'Ann Rao' }, { memberId: BOB, memberName: 'myratripsy', isRegistered: false }] });
      await typeAmount(amount);
      if (share) {
        await click('Several people');
        await type(field('You paid'), payer);
        await click('By amount');
        await type(field('You share'), share);
      }
      for (const width of [320, 390]) {
        const copy = renderAtWidth(page().querySelector('dialog')!, width);
        const dialog = copy.querySelector('dialog')!;
        dialog.close();
        dialog.showModal();
        expect([...dialog.querySelectorAll('*')].filter(e => e.scrollWidth > e.clientWidth + 1 && e.clientWidth && !e.matches('input, .sr-only')).map(e => e.outerHTML.slice(0, 90)))
          .withContext(`cut off at ${width}px`).toEqual([]);
        const rows = [...copy.querySelectorAll<HTMLElement>('[aria-labelledby=expense-split] label')].map(label => label.offsetHeight);
        expect(Math.max(...rows)).withContext(`the highest row at ${width}px`).toBeLessThan(100);
        copy.defaultView!.frameElement!.remove();
      }
    });
  }

  it('takes no more digits than the largest amount has, in every amount', async () => {
    await open();
    await typeAmount('99999999.99');
    await click('Several people');
    await click('By amount');
    for (const input of [page().querySelector<HTMLInputElement>('#expense-amount')!, field('You paid'), field('You share')]) {
      for (const [typed, kept] of [['99999999.99', '99999999.99'], ['99999999.999', '99999999.99'], ['5' + '0'.repeat(30), '50000000000'], ['1234567890.5', '1234567890']]) {
        await type(input, typed);
        expect(input.value).toBe(kept);
      }
    }
    expect(fixture.componentInstance.amount).withContext('what would be saved').toBe(1234567890);
  });

  it('shows no shares of an amount over the limit, nor what is left to assign', async () => {
    await open();
    await typeAmount('100000000');
    expect(page().querySelector('[aria-labelledby=expense-split]')!.textContent).not.toContain('₹');
    await typeAmount('99999999.99');
    expect(shares()).toEqual(['₹3,33,33,333.33', '₹3,33,33,333.33', '₹3,33,33,333.33']);

    await click('Several people');
    await click('By amount');
    expect(notes()).toEqual(['Payments match the total', 'Shares match the total']);
    await typeAmount('100000000');
    expect(notes()).toEqual([]);
  });

  describe('currency', () => {
    const MIXED = GROUPS.map((group, i) => ({ ...group, currency: ['INR', 'USD', 'AED'][i] }));
    const names = () => [...page().querySelector<HTMLSelectElement>('#expense-group')!.options].map(option => option.text);
    afterEach(() => localStorage.removeItem('lastGroupId'));

    it('follows the group, in every amount, and is saved with the expense', async () => {
      await open({ groups: MIXED });
      expect(names()).toEqual(['Goa trip · INR', 'Flat 302 · USD', 'Office · AED']);
      await typeAmount('500');
      await typeName('Dinner');
      expect([text('.big-amount'), shares()[0]]).toEqual(['₹', '₹166.66']);
      await choose('#expense-group', 'Flat 302 · USD');
      groupRequest(20).flush({ members: people(ANN, BOB) });
      await refresh();
      expect([text('.big-amount'), shares()[0], footer()]).toEqual(['$', '$250.00', 'You get back $250.00']);
      await click('By amount');
      expect(text('.money-field')).toBe('$');
      await type(field('Bob share'), '200');
      expect(notes()).toContain('$50.00 left to assign');
      await type(field('Bob share'), '250');
      await click('Add expense');
      expect([sent[0].groupId, sent[0].currency]).toEqual([20, 'USD']);
    });

    it('is not in the list when all groups have the same, nor sent when the API does not say', async () => {
      await open({ groups: GROUPS });
      expect(names()).toEqual(['Goa trip', 'Flat 302', 'Office']);
      await typeAmount('90');
      await typeName('Dinner');
      await click('Add expense');
      expect('currency' in sent[0]).toBeFalse();
    });

    it('changes in the open form when someone changed it meanwhile, and the amount stays', async () => {
      await open({ groupId: 20, groups: [MIXED[1]] });
      await typeAmount('90');
      fixture.componentRef.setInput('groups', [{ ...MIXED[1], currency: 'EUR' }]);
      await refresh();
      expect([text('.big-amount'), fixture.componentInstance.amount]).toEqual(['€', 90]);
    });

    for (const [start, last, expected] of [['USD', 10, 20], ['INR', 10, 10], ['GBP', 30, 30], [undefined, 30, 30]] as const) {
      it(`starts with group ${expected} when Home shows ${start} and the last one was ${last}`, async () => {
        localStorage.setItem('lastGroupId', `${last}`);
        await open({ groupId: undefined, members: [], groups: MIXED, startCurrency: start });
        expect(fixture.componentInstance.groupId).toBe(expected);
        groupRequest(expected);
      });
    }

    it('is in the message about the limit', async () => {
      await open({ groupId: 20, groups: [MIXED[1]] });
      await typeAmount('100000000');
      expect(footer()).toBe('The most you can enter is $99,999,999.99');
    });
  });
});

import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../../environments/environment';
import { ExpenseCategory } from '../../splitz.model';
import { ExpenseModalComponent } from './expense-modal.component';

// Exactly what the form sends. Recorded with the form before #265, which must send the same for the same input.
describe('ExpenseModalComponent payload', () => {
  let form: ExpenseModalComponent;

  function open(details?: { amount: number; splits: number[]; payments: Record<number, number>; primary?: number }, people = [11, 12, 13]) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(ExpenseModalComponent);
    form = fixture.componentInstance;
    Object.assign(form, {
      groupId: 4, currentUserId: 11, addOrEdit: details ? 'Edit' : 'Add', expenseId: details ? 9 : null,
      members: people.map(id => ({ memberId: id, memberName: `M${id}` }))
    });
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(r => r.url.endsWith('/capabilities')).flush({ multiplePayers: true });
    if (details) {
      const payers = Object.entries(details.payments).map(([id, amount]) => ({ userId: +id, userName: `M${id}`, amount }));
      http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.GET_EXPENSE_DETAILS}/9`).flush({
        success: true,
        data: {
          expenseId: 9, name: 'Dinner', amount: details.amount, category: ExpenseCategory.Food,
          paidBy: { userId: details.primary ?? payers[0].userId }, payments: payers,
          splits: details.splits.map((amount, i) => ({ userId: 11 + i, amount })).filter(s => s.amount)
        }
      });
    } else {
      form.splitMembers.forEach(m => (m.isSelected = true)); // before #265 nobody was selected at first
      form.description = 'Dinner';
      form.selectedCategory = ExpenseCategory.Food;
    }
    fixture.detectChanges();
  }

  function total(amount: number) {
    form.amount = amount;
    form.onAmountChange();
  }

  function share(id: number, amount: number) {
    const member = form.splitMembers.find(m => m.id === id)!;
    member.customAmount = amount;
    form.onCustomAmountChange(member);
  }

  function sent() {
    let payload: any;
    form.save.subscribe(e => (payload = e));
    form.edit.subscribe(e => (payload = e));
    form.saveExpense();
    const { idempotencyKey, ...rest } = payload;
    expect(!!idempotencyKey).toBe(form.addOrEdit === 'Add');
    return rest;
  }

  const splits = (...amounts: number[]) => amounts.map((amount, i) => ({ userId: 11 + i, amount }));

  it('add, equally', () => {
    open();
    total(100);
    expect(sent()).toEqual({
      groupId: 4, amount: 100, name: 'Dinner', paidByUserId: 11, payments: [{ userId: 11, amount: 100 }],
      category: ExpenseCategory.Food, splitDetails: splits(33.34, 33.33, 33.33)
    });
  });

  it('add, equally, paid by another person and not shared by everyone', () => {
    open();
    total(0.05);
    form.paidBy = 13;
    form.splitMembers[0].isSelected = false;
    form.onMemberToggle();
    expect(sent()).toEqual({
      groupId: 4, amount: 0.05, name: 'Dinner', paidByUserId: 13, payments: [{ userId: 13, amount: 0.05 }],
      category: ExpenseCategory.Food, splitDetails: [{ userId: 12, amount: 0.03 }, { userId: 13, amount: 0.02 }]
    });
  });

  it('add, by amount without typing a share: equal shares, also when the total is typed afterwards', () => {
    open();
    form.setSplitMode(true);
    total(200);
    expect(sent()).toEqual({
      groupId: 4, amount: 200, name: 'Dinner', paidByUserId: 11, payments: [{ userId: 11, amount: 200 }],
      category: ExpenseCategory.Food, splitDetails: splits(66.67, 66.67, 66.66)
    });
  });

  it('add, by amount', () => {
    open();
    total(100);
    form.setSplitMode(true);
    share(11, 10.5);
    share(12, 0);
    share(13, 89.5);
    expect(sent()).toEqual({
      groupId: 4, amount: 100, name: 'Dinner', paidByUserId: 11, payments: [{ userId: 11, amount: 100 }],
      category: ExpenseCategory.Food, splitDetails: splits(10.5, 0, 89.5)
    });
  });

  it('add, several payers', () => {
    open();
    total(100.01);
    form.setMultiplePayers(true);
    form.paidAmounts = { 11: 0, 12: 50.01, 13: 50 };
    expect(sent()).toEqual({
      groupId: 4, amount: 100.01, name: 'Dinner', paidByUserId: 12,
      payments: [{ userId: 12, amount: 50.01 }, { userId: 13, amount: 50 }],
      category: ExpenseCategory.Food, splitDetails: splits(33.34, 33.34, 33.33)
    });
  });

  it('edit of the name of an equal split: every share stays, whoever has the extra paisa', () => {
    open({ amount: 100, splits: [33.33, 33.33, 33.34], payments: { 12: 100 } });
    form.description = 'Renamed';
    expect(sent()).toEqual({
      expenseId: 9, groupId: 4, amount: 100, name: 'Renamed', paidByUserId: 12, payments: [{ userId: 12, amount: 100 }],
      category: ExpenseCategory.Food, splitDetails: splits(33.33, 33.33, 33.34)
    });
  });

  describe('edit of an old equal split of 400, where the first person has the extra paisa:', () => {
    const old = splits(133.34, 133.33, 133.33);
    const today = splits(133.33, 133.34, 133.33);
    const pick = (id: number, selected: boolean) => {
      form.splitMembers.find(m => m.id === id)!.isSelected = selected;
      form.onMemberToggle();
    };
    beforeEach(() => open({ amount: 400, splits: [133.34, 133.33, 133.33], payments: { 11: 400 } }));

    it('another amount is split anew, and the old amount has the old shares again', () => {
      total(700);
      expect([...form.shares().values()]).toEqual([233.33, 233.33, 233.34]);
      total(400);
      expect(sent().splitDetails).toEqual(old);
    });

    it('without someone it is split anew, and with them again it has the old shares', () => {
      pick(13, false);
      expect([...form.shares()]).toEqual([[11, 200], [12, 200]]);
      pick(13, true);
      expect(sent().splitDetails).toEqual(old);
    });

    it('"By amount" starts with the old shares, and going back to "Equally" keeps them', () => {
      form.setSplitMode(true);
      expect(form.splitMembers.map(m => m.customAmount)).toEqual([133.34, 133.33, 133.33]);
      form.setSplitMode(false);
      expect(sent().splitDetails).toEqual(old);
    });

    it('typed amounts are gone after going back to "Equally"', () => {
      form.setSplitMode(true);
      share(11, 400);
      form.setSplitMode(false);
      expect(sent().splitDetails).toEqual(old);
    });

    it('a new expense follows the rule of today', () => {
      TestBed.resetTestingModule();
      open();
      total(400);
      expect(sent().splitDetails).toEqual(today);
    });
  });

  it('edit of an equal split that misses the total by a paisa: split anew, so that what is shown is what is saved', () => {
    open({ amount: 200, splits: [66.67, 66.67, 66.67], payments: { 11: 200 } });
    expect(sent().splitDetails).toEqual(splits(66.67, 66.67, 66.66));
  });

  it('the order in which the people arrive changes nothing', () => {
    for (const mode of [false, true]) {
      open(undefined, [13, 11, 12]);
      total(400);
      form.setSplitMode(mode);
      expect(sent().splitDetails).toEqual(splits(133.33, 133.34, 133.33));
      TestBed.resetTestingModule();
    }
  });

  it('edit of an uneven split, without everyone', () => {
    open({ amount: 500, splits: [120.25, 379.75, 0], payments: { 13: 500 } });
    form.description = 'Renamed';
    expect(sent()).toEqual({
      expenseId: 9, groupId: 4, amount: 500, name: 'Renamed', paidByUserId: 13, payments: [{ userId: 13, amount: 500 }],
      category: ExpenseCategory.Food, splitDetails: splits(120.25, 379.75)
    });
  });

  it('edit of an uneven split that is one paisa off, as older versions saved it', () => {
    open({ amount: 200, splits: [100, 50, 49.99], payments: { 11: 200 } });
    expect(sent()).toEqual({
      expenseId: 9, groupId: 4, amount: 200, name: 'Dinner', paidByUserId: 11, payments: [{ userId: 11, amount: 200 }],
      category: ExpenseCategory.Food, splitDetails: splits(100, 50, 49.99)
    });
  });

  it('edit with several payers: the primary payer stays', () => {
    open({ amount: 1000, splits: [333.34, 333.33, 333.33], payments: { 11: 400, 12: 600 }, primary: 12 });
    expect(sent()).toEqual({
      expenseId: 9, groupId: 4, amount: 1000, name: 'Dinner', paidByUserId: 12,
      payments: [{ userId: 11, amount: 400 }, { userId: 12, amount: 600 }],
      category: ExpenseCategory.Food, splitDetails: splits(333.34, 333.33, 333.33)
    });
  });

  it('edit from several payers to one', () => {
    open({ amount: 1000, splits: [333.34, 333.33, 333.33], payments: { 11: 400, 12: 600 }, primary: 12 });
    form.setMultiplePayers(false);
    form.paidBy = 11;
    expect(sent()).toEqual({
      expenseId: 9, groupId: 4, amount: 1000, name: 'Dinner', paidByUserId: 11, payments: [{ userId: 11, amount: 1000 }],
      category: ExpenseCategory.Food, splitDetails: splits(333.34, 333.33, 333.33)
    });
  });
});

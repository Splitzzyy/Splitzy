import { of } from 'rxjs';
import { ExpenseModalComponent } from './expense-modal.component';
import { SplitzService } from '../../services/splitz.service';
import { OcrService } from '../../services/ocr.service';

// Multiple payers in the expense modal (#189), without rendering it
describe('ExpenseModalComponent payers', () => {
  let component: ExpenseModalComponent;

  function setUp(mode: 'Add' | 'Edit' = 'Add', details?: any, multiplePayersSupported = true) {
    const service = {
      onGetExpenseDetails: () => of({ success: true, data: details }),
      supportsMultiplePayers: () => of(multiplePayersSupported),
      show: () => {}
    } as unknown as SplitzService;
    component = new ExpenseModalComponent(service, {} as OcrService);
    component.groupId = 1;
    component.currentUserId = 1;
    component.addOrEdit = mode;
    component.expenseId = mode === 'Edit' ? 9 : null;
    component.members = [1, 2, 3].map(id => ({ memberId: id, memberName: `M${id}` }));
    component.ngOnInit();
    if (mode === 'Add') {
      component.amount = 1000;
      component.description = 'Dinner';
      component.splitMembers.forEach(m => (m.isSelected = true));
    }
  }

  function saved(): any {
    let payload: any;
    component.save.subscribe((e: any) => (payload = e));
    component.edit.subscribe((e: any) => (payload = e));
    component.saveExpense();
    return payload;
  }

  const details = (payments: { userId: number; amount: number }[], primary = payments[0].userId) => ({
    expenseId: 9, name: 'Dinner', amount: 1000, category: 0,
    paidBy: { userId: primary, userName: `M${primary}` },
    splits: [1, 2, 3].map(id => ({ userId: id, userName: `M${id}`, amount: id === 1 ? 333.34 : 333.33 })),
    payments: payments.map(p => ({ ...p, userName: `M${p.userId}` }))
  });

  it('single payer: an edit sends a one-entry payments list, so the API never answers 409', () => {
    setUp('Edit', details([{ userId: 2, amount: 1000 }]));
    component.paidBy = 3;

    const payload = saved();

    expect(payload.paidByUserId).toBe(3);
    expect(payload.payments).toEqual([{ userId: 3, amount: 1000 }]);
  });

  it('turning multiple payers on starts from the current payer paying it all', () => {
    setUp();
    component.paidBy = 2;

    component.setMultiplePayers(true);

    expect(component.paidAmounts).toEqual({ 1: 0, 2: 1000, 3: 0 });
    expect(component.isValid()).toBeTrue();
  });

  it('multiple payers: Save stays disabled until the payments add up to the total', () => {
    setUp();
    component.setMultiplePayers(true);

    component.paidAmounts = { 1: 600, 2: 300, 3: 0 };
    expect(component.getPaymentsRemaining()).toBe(100);
    expect(component.isValid()).toBeFalse();

    component.paidAmounts = { 1: 600, 2: 450, 3: 0 };
    expect(component.getPaymentsRemaining()).toBe(-50);
    expect(component.isValid()).toBeFalse();

    component.paidAmounts = { 1: 600, 2: 400, 3: 0 };
    expect(component.getPaymentsRemaining()).toBe(0);
    expect(component.isValid()).toBeTrue();
  });

  it('multiple payers: a negative amount is never valid', () => {
    setUp();
    component.setMultiplePayers(true);

    component.paidAmounts = { 1: 1100, 2: -100, 3: 0 };

    expect(component.isValid()).toBeFalse();
  });

  it('multiple payers: sends only members who paid; paidByUserId is the first of them', () => {
    setUp();
    component.setMultiplePayers(true);
    component.paidAmounts = { 1: 0, 2: 600, 3: 400 };

    const payload = saved();

    expect(payload.payments).toEqual([{ userId: 2, amount: 600 }, { userId: 3, amount: 400 }]);
    expect(payload.paidByUserId).toBe(2);
  });

  it('multiple payers: odd paise (₹100.01 as 50.01 + 50.00) add up exactly', () => {
    setUp();
    component.amount = 100.01;
    component.setMultiplePayers(true);
    component.paidAmounts = { 1: 50.01, 2: 50, 3: 0 };

    expect(component.isValid()).toBeTrue();
    expect(saved().payments).toEqual([{ userId: 1, amount: 50.01 }, { userId: 2, amount: 50 }]);
  });

  it('editing an expense with several payers opens with them filled in', () => {
    setUp('Edit', details([{ userId: 2, amount: 600 }, { userId: 3, amount: 400 }]));

    expect(component.multiplePayers).toBeTrue();
    expect(component.paidAmounts).toEqual({ 1: 0, 2: 600, 3: 400 });
    expect(component.paidBy).toBe(2);
    expect(component.isValid()).toBeTrue();
  });

  it('editing an expense with one payer keeps the single payer picker', () => {
    setUp('Edit', details([{ userId: 2, amount: 1000 }]));

    expect(component.multiplePayers).toBeFalse();
    expect(component.paidBy).toBe(2);
  });

  it('changing the total keeps the entered payments and shows how far off they are', () => {
    setUp();
    component.setMultiplePayers(true);
    component.paidAmounts = { 1: 600, 2: 400, 3: 0 };

    component.amount = 1200;
    component.onAmountChange();

    expect(component.paidAmounts).toEqual({ 1: 600, 2: 400, 3: 0 });
    expect(component.getPaymentsRemaining()).toBe(200);
    expect(component.isValid()).toBeFalse();
  });

  it('turning multiple payers off goes back to one payer paying it all', () => {
    setUp();
    component.paidBy = 3;
    component.setMultiplePayers(true);
    component.paidAmounts = { 1: 600, 2: 400, 3: 0 };

    component.setMultiplePayers(false);

    expect(saved().payments).toEqual([{ userId: 3, amount: 1000 }]);
  });

  it('editing only the name keeps the primary payer, even when another payer comes first in member order', () => {
    setUp('Edit', details([{ userId: 1, amount: 400 }, { userId: 2, amount: 600 }], 2));
    component.description = 'Renamed';

    const payload = saved();

    expect(payload.paidByUserId).toBe(2);
    expect(payload.payments).toEqual([{ userId: 1, amount: 400 }, { userId: 2, amount: 600 }]);
  });

  it('the primary payer no longer paying anything: the first remaining payer becomes primary', () => {
    setUp('Edit', details([{ userId: 1, amount: 400 }, { userId: 2, amount: 600 }], 2));
    component.paidAmounts = { 1: 400, 2: 0, 3: 600 };

    expect(saved().paidByUserId).toBe(1);
  });

  it('multiple payers are offered only when the API supports them', () => {
    setUp('Add', undefined, true);
    expect(component.multiplePayersSupported).toBeTrue();

    setUp('Add', undefined, false);
    expect(component.multiplePayersSupported).toBeFalse();
  });

  it('older API: still sends a one-entry payments list, which it ignores harmlessly', () => {
    setUp('Add', undefined, false);
    component.paidBy = 2;

    const payload = saved();

    expect(payload.paidByUserId).toBe(2);
    expect(payload.payments).toEqual([{ userId: 2, amount: 1000 }]);
  });
});

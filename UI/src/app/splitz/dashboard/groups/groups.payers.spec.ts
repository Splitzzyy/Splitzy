import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { GroupsComponent } from './groups.component';
import { SplitzService } from '../../services/splitz.service';

// Multiple payers in the group view (#189), without rendering it
describe('GroupsComponent payers', () => {
  let component: GroupsComponent;
  let service: jasmine.SpyObj<SplitzService>;

  beforeEach(() => {
    service = jasmine.createSpyObj<SplitzService>('SplitzService', ['show', 'onUpdateExpense']);
    component = new GroupsComponent({} as ActivatedRoute, {} as Router, {} as Location, service);
    component.groupId = 7;
  });

  const twoPayers = {
    expenseId: 5,
    payments: [{ userId: 1, userName: 'Alice Smith', amount: 600 }, { userId: 2, userName: 'Bob Jones', amount: 400 }]
  };

  it('list row: "Paid by X +N" when several people paid', () => {
    expect(component.paidByLabel({ paidBy: 'Alice Smith', payerCount: 3 })).toBe('Alice S. +2');
  });

  it('list row: just the payer when one person paid (or an older API without payerCount)', () => {
    expect(component.paidByLabel({ paidBy: 'Alice Smith', payerCount: 1 })).toBe('Alice S.');
    expect(component.paidByLabel({ paidBy: 'Alice Smith' })).toBe('Alice S.');
  });

  it('details: lists every payer when several paid', () => {
    component.expenseDetailsCache.set(5, twoPayers);

    expect(component.getExpensePayers(5).map(p => [p.userName, p.amount])).toEqual([['Alice Smith', 600], ['Bob Jones', 400]]);
  });

  it('details: no payer list for a single payer (the row already says who paid)', () => {
    component.expenseDetailsCache.set(5, { expenseId: 5, payments: [{ userId: 1, userName: 'Alice Smith', amount: 1000 }] });

    expect(component.getExpensePayers(5)).toEqual([]);
    expect(component.getExpensePayers(6)).toEqual([]);
  });

  it('CSV: primary payer +N, the same whether or not the row was expanded', () => {
    expect(component.csvPaidBy({ paidBy: 'Alice Smith', payerCount: 2 })).toBe('Alice Smith +1');
    component.expenseDetailsCache.set(5, twoPayers);
    expect(component.csvPaidBy({ paidBy: 'Alice Smith', payerCount: 2 })).toBe('Alice Smith +1');
  });

  it('CSV: just the payer for one (or an older API without payerCount)', () => {
    expect(component.csvPaidBy({ paidBy: 'Alice Smith', payerCount: 1 })).toBe('Alice Smith');
    expect(component.csvPaidBy({ paidBy: 'Alice Smith' })).toBe('Alice Smith');
  });

  it('CSV export starts with a UTF-8 BOM, so Excel reads non-ASCII names correctly', async () => {
    let blob: Blob | undefined;
    spyOn(URL, 'createObjectURL').and.callFake((b: Blob | MediaSource) => { blob = b as Blob; return 'blob:test'; });
    spyOn(HTMLAnchorElement.prototype, 'click');
    component.groupData = { name: 'Trip' } as any;
    component.expenses = [{ createdAt: '2026-12-15T10:00:00', name: 'Chai', amount: 100, paidBy: 'Ānanya', payerCount: 2, youOwe: 0, youLent: 50 }];

    component.exportToExcel();

    const bytes = new Uint8Array(await blob!.arrayBuffer());
    expect(Array.from(bytes.slice(0, 3))).toEqual([0xEF, 0xBB, 0xBF]);
    expect(new TextDecoder().decode(bytes)).toContain('"Ānanya +1"');
  });

  it('edit answered 409: explains, drops the stale details and reloads the group', () => {
    service.onUpdateExpense.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409, error: 'several payers' })));
    const reload = spyOn<any>(component, 'fetchGroupData');
    component.expenseDetailsCache.set(5, twoPayers);

    component.handleExpenseEdit({ expenseId: 5 });

    expect(service.show).toHaveBeenCalledWith('This expense has several payers. Reopen it to edit.', 'error');
    expect(component.expenseDetailsCache.has(5)).toBeFalse();
    expect(reload).toHaveBeenCalledWith(7);
  });

  it('edit succeeded: drops the cached details, so the expanded row shows the new payers', () => {
    service.onUpdateExpense.and.returnValue(of({}));
    spyOn<any>(component, 'fetchGroupData');
    component.expenseDetailsCache.set(5, twoPayers);

    component.handleExpenseEdit({ expenseId: 5 });

    expect(component.expenseDetailsCache.has(5)).toBeFalse();
  });

  it('edit answered 400: shows the API message, no reload', () => {
    service.onUpdateExpense.and.returnValue(throwError(() => new HttpErrorResponse({ status: 400, error: 'Payments must add up to the expense amount' })));
    const reload = spyOn<any>(component, 'fetchGroupData');

    component.handleExpenseEdit({ expenseId: 5 });

    expect(service.show).toHaveBeenCalledWith('Payments must add up to the expense amount', 'error');
    expect(reload).not.toHaveBeenCalled();
  });
});

import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { ExpenseModalComponent } from './expense-modal.component';

describe('ExpenseModalComponent', () => {
  let component: ExpenseModalComponent;
  let fixture: ComponentFixture<ExpenseModalComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ExpenseModalComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    })
    .compileComponents();

    fixture = TestBed.createComponent(ExpenseModalComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('gives every new form its own idempotency key, also for an identical expense', () => {
    const keys = [1, 2].map(() => {
      const form = TestBed.createComponent(ExpenseModalComponent).componentInstance;
      let key = '';
      form.save.subscribe(e => (key = e.idempotencyKey));
      Object.assign(form, { addOrEdit: 'Add', groupId: 1, amount: 100, description: 'Tea', paidBy: 7, members: [{ memberId: 7, memberName: 'Me' }] });
      form.ngOnInit();
      form.splitMembers[0].isSelected = true;
      form.saveExpense();
      return key;
    });
    expect(keys[0]).toBeTruthy();
    expect(keys[1]).toBeTruthy();
    expect(keys[0]).not.toBe(keys[1]);
  });
});

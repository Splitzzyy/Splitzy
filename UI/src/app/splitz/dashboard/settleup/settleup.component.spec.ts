import { ComponentFixture, TestBed } from '@angular/core/testing';

import { SettleupComponent } from './settleup.component';

describe('SettleupComponent', () => {
  let component: SettleupComponent;
  let fixture: ComponentFixture<SettleupComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [SettleupComponent]
    })
    .compileComponents();

    fixture = TestBed.createComponent(SettleupComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('keeps the key when the same people are picked again (the selects give strings)', () => {
    const sent: any[] = [];
    component.save.subscribe(payment => sent.push(payment));
    component.settleUpData = { groupId: 1, paidByUserId: 7, paidToUserId: 8, amount: 50 };
    component.onSubmit();
    component.settleUpData = { ...component.settleUpData, paidByUserId: '7' as any, paidToUserId: '8' as any };
    component.onSubmit();
    expect(sent[0].idempotencyKey).toBeTruthy();
    expect(sent[1]).toEqual(sent[0]);
  });
});

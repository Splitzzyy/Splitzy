import { of } from 'rxjs';
import { ExpenseModalComponent } from './expense-modal.component';
import { SplitzService } from '../../services/splitz.service';
import { OcrService } from '../../services/ocr.service';
import { toPaise } from '../../utils/split-amounts.util';

// Split logic of the expense modal, without rendering it
describe('ExpenseModalComponent splits', () => {
  let component: ExpenseModalComponent;

  function setUp(amount: number, memberCount: number, selected: number[]) {
    component = new ExpenseModalComponent({ supportsMultiplePayers: () => of(true) } as unknown as SplitzService, {} as OcrService);
    component.groupId = 1;
    component.addOrEdit = 'Add';
    component.members = Array.from({ length: memberCount }, (_, i) => ({ memberId: i + 1, memberName: `M${i + 1}` }));
    component.ngOnInit();
    component.amount = amount;
    component.description = 'Dinner';
    component.paidBy = 1;
    component.splitMembers.forEach(m => (m.isSelected = selected.includes(m.id)));
  }

  function savedSplits(): { userId: number; amount: number }[] {
    let saved: any;
    component.save.subscribe((e: any) => (saved = e));
    component.saveExpense();
    return saved.splitDetails;
  }

  it('equal split gives each selected member a share; the shares add up exactly', () => {
    setUp(200, 4, [1, 2, 3]);

    expect(component.splitMembers.map(m => component.getSplitAmount(m))).toEqual([66.67, 66.67, 66.66, 0]);
    const splits = savedSplits();
    expect(splits.map(s => s.userId)).toEqual([1, 2, 3]);
    expect(splits.reduce((sum, s) => sum + toPaise(s.amount), 0)).toBe(20000);
  });

  it('member not in the split shows a share of 0', () => {
    setUp(100, 3, [1, 2]);

    expect(component.getSplitAmount(component.splitMembers[2])).toBe(0);
  });

  for (const [amount, people] of [[100, 6], [298.09, 3], [282.11, 7], [0.05, 3]]) {
    it(`saves ₹${amount} split ${people} ways adding up to the amount`, () => {
      setUp(amount, people, Array.from({ length: people }, (_, i) => i + 1));

      expect(savedSplits().reduce((sum, s) => sum + toPaise(s.amount), 0)).toBe(toPaise(amount));
    });
  }

  it('custom shares 1 paisa off are accepted (older expenses), 2 paise off are not', () => {
    setUp(200, 3, [1, 2, 3]);
    component.isUnequalSplit = true;

    component.splitMembers.forEach(m => (m.customAmount = 66.67));
    expect(component.isSplitValid()).toBeTrue();

    component.splitMembers[0].customAmount = 66.68;
    expect(component.isSplitValid()).toBeFalse();
  });

  it('rejects amounts and descriptions the API cannot store', () => {
    setUp(99_999_999.99, 2, [1, 2]);
    expect(component.isValid()).toBeTrue();

    component.amount = 100_000_000;
    expect(component.isValid()).toBeFalse();

    component.amount = 100;
    component.description = 'x'.repeat(256);
    expect(component.isValid()).toBeFalse();
    component.description = 'x'.repeat(255);
    expect(component.isValid()).toBeTrue();
  });
});

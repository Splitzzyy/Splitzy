import { TestBed } from '@angular/core/testing';
import { ExpenseCategory } from '../splitz/splitz.model';
import { ReceiptComponent } from './receipt.component';

describe('ReceiptComponent', () => {
  const show = (category?: ExpenseCategory | 'payment' | null, amount = 400) => {
    const fixture = TestBed.createComponent(ReceiptComponent);
    fixture.componentRef.setInput('title', 'Dinner');
    fixture.componentRef.setInput('day', 'Thu 31 Dec 2026');
    fixture.componentRef.setInput('amount', amount);
    fixture.componentRef.setInput('category', category);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  };

  it('has the colors of the category, the other way round for its icon', () => {
    for (const [category, paper, ink] of [[ExpenseCategory.Food, 'food-bg', 'food'], ['payment', 'get-bg', 'get'], [undefined, 'tint', 'on-tint']] as const) {
      const page = show(category);
      expect(page.querySelector('.top')!.classList).toContain(`bg-${paper}`);
      const { background, color } = page.querySelector<HTMLElement>('.paper > span')!.style;
      expect([background, color]).toEqual([`var(--${ink})`, `var(--${paper})`]);
    }
  });

  for (const amount of [99999.99, 999999.99, 99999999.99]) {
    it(`keeps ${amount} on one line on a 320px phone`, () => {
      const page = show('payment', amount);
      page.style.width = '280px';
      const line = page.querySelectorAll<HTMLElement>('.top p')[0];
      expect(line.offsetHeight).toBeLessThan(1.5 * parseFloat(getComputedStyle(line).fontSize));
      expect(line.scrollWidth).toBeLessThanOrEqual(line.clientWidth);
    });
  }
});

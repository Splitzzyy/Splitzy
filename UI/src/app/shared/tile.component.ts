import { Component, Input } from '@angular/core';
import { ExpenseCategory } from '../splitz/splitz.model';
import { IconComponent } from './icon.component';
import { IconName } from './icons';

const LOOKS: Record<number | string, { icon: IconName; colors: string }> = {
  [ExpenseCategory.Food]: { icon: 'utensils', colors: 'bg-food-bg text-food' },
  [ExpenseCategory.Travel]: { icon: 'luggage', colors: 'bg-travel-bg text-travel' },
  [ExpenseCategory.Transportation]: { icon: 'car', colors: 'bg-transport-bg text-transport' },
  [ExpenseCategory.Utilities]: { icon: 'zap', colors: 'bg-utilities-bg text-utilities' },
  [ExpenseCategory.Housing]: { icon: 'house', colors: 'bg-housing-bg text-housing' },
  [ExpenseCategory.Shopping]: { icon: 'shopping-bag', colors: 'bg-tint text-on-tint' },
  payment: { icon: 'arrow-left-right', colors: 'bg-get-bg text-get' }
};
const OTHER = { icon: 'receipt-text', colors: 'bg-tint text-on-tint' } as const;

/** The colored square with the icon of an expense category, or of a payment. */
@Component({
  selector: 'app-tile',
  imports: [IconComponent],
  host: {
    '[class]': '"inline-flex flex-none items-center justify-center rounded-field " + look.colors',
    '[style.width.px]': 'size', '[style.height.px]': 'size'
  },
  template: `<app-icon [name]="icon ?? look.icon" [size]="size / 2" />`
})
export class TileComponent {
  @Input() category?: ExpenseCategory | 'payment' | null;
  /** Instead of the category's own icon */
  @Input() icon?: IconName;
  @Input() size = 40;

  get look() {
    return LOOKS[this.category ?? ''] ?? OTHER;
  }
}

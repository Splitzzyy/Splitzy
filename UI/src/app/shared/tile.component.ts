import { Component, Input } from '@angular/core';
import { ExpenseCategory } from '../splitz/splitz.model';
import { IconComponent } from './icon.component';
import { IconName } from './icons';

export interface Look { icon: IconName; colors: string }

export const LOOKS: Record<number | string, Look> = {
  [ExpenseCategory.Food]: { icon: 'utensils', colors: 'bg-food-bg text-food' },
  [ExpenseCategory.Travel]: { icon: 'luggage', colors: 'bg-travel-bg text-travel' },
  [ExpenseCategory.Transportation]: { icon: 'car', colors: 'bg-transport-bg text-transport' },
  [ExpenseCategory.Utilities]: { icon: 'zap', colors: 'bg-utilities-bg text-utilities' },
  [ExpenseCategory.Housing]: { icon: 'house', colors: 'bg-housing-bg text-housing' },
  [ExpenseCategory.Shopping]: { icon: 'shopping-bag', colors: 'bg-tint text-on-tint' },
  payment: { icon: 'arrow-left-right', colors: 'bg-get-bg text-get' }
};
const OTHER: Look = { icon: 'receipt-text', colors: 'bg-tint text-on-tint' };

export const lookOf = (category?: ExpenseCategory | 'payment' | null) => LOOKS[category ?? ''] ?? OTHER;
/** For a bar or a dot with bg-current. The common look has a text color that is nearly black: the brand color instead */
export const strongColor = ({ colors }: Look) => colors.endsWith('text-on-tint') ? 'text-brand' : colors.split(' ')[1];

/** The colored circle with the icon of an expense category, or of a payment. */
@Component({
  selector: 'app-tile',
  imports: [IconComponent],
  host: {
    '[class]': '"inline-flex flex-none items-center justify-center rounded-full " + shown.colors',
    '[style.width.px]': 'size', '[style.height.px]': 'size'
  },
  template: `<app-icon [name]="icon ?? shown.icon" [size]="size / 2" />`
})
export class TileComponent {
  @Input() category?: ExpenseCategory | 'payment' | null;
  /** Instead of the category's own icon */
  @Input() icon?: IconName;
  /** Instead of the category's icon and colors: groupLook(name) */
  @Input() look?: Look;
  @Input() size = 40;

  get shown(): Look {
    return this.look ?? lookOf(this.category);
  }
}

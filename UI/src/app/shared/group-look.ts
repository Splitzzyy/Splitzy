import { ExpenseCategory } from '../splitz/splitz.model';
import { Look, LOOKS } from './tile.component';

/** The first that fits wins. */
const WORDS: [RegExp, ExpenseCategory][] = [
  [/trip|tour|travel|holiday|vacation|trek/i, ExpenseCategory.Travel],
  [/flat|home|house|room|\b(rent|pg)\b/i, ExpenseCategory.Housing],
  [/lunch|dinner|food|\bmess\b|breakfast/i, ExpenseCategory.Food],
  [/\b(car|cab|ride|fuel)\b/i, ExpenseCategory.Transportation]
];
const OTHER: Look = { icon: 'users', colors: 'bg-tint text-on-tint' };

/** Icon and colors of a group. Groups have no type, so its name decides: <app-tile [look]="..." /> */
export function groupLook(name: string): Look {
  const category = WORDS.find(([words]) => words.test(name))?.[1];
  return category ? LOOKS[category] : OTHER;
}

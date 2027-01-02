import { ExpenseCategory } from '../splitz/splitz.model';
import { MoneyPipe } from './money.pipe';
import { Look, LOOKS } from './tile.component';

/** The first that fits wins. */
const WORDS: [RegExp, ExpenseCategory][] = [
  [/trip|tour|travel|holiday|vacation|trek/i, ExpenseCategory.Travel],
  [/flat|home|house|room|\b(rent|pg)\b/i, ExpenseCategory.Housing],
  [/lunch|dinner|food|\bmess\b|breakfast/i, ExpenseCategory.Food],
  [/\b(car|cab|ride|fuel)\b/i, ExpenseCategory.Transportation]
];
const COLORS = [ExpenseCategory.Food, ExpenseCategory.Travel, ExpenseCategory.Transportation, ExpenseCategory.Utilities, ExpenseCategory.Housing, ExpenseCategory.Shopping]
  .map(category => LOOKS[category].colors);

/** Icon and colors of a group. Groups have no type, so its name decides, for a name without such a word by its letters: <app-tile [look]="..." /> */
export function groupLook(name: string): Look {
  const category = WORDS.find(([words]) => words.test(name))?.[1];
  return category ? LOOKS[category]
    : { icon: 'users', colors: COLORS[[...name].reduce((sum, letter) => sum + letter.codePointAt(0)!, 0) % COLORS.length] };
}

const money = new MoneyPipe();

/** A person's balance in a group, in words and with its color. */
export function groupBalance(net: number, currency: string | undefined): { balance: string; color: string } {
  return net > 0 ? { balance: `You get ${money.transform(net, currency)}`, color: 'text-get' }
    : net < 0 ? { balance: `You owe ${money.transform(-net, currency)}`, color: 'text-owe' }
      : { balance: 'Settled', color: 'text-mute' };
}

import { currencySymbol, RUPEES } from '../../../shared/money.pipe';
import { ExpenseCategory } from '../../splitz.model';
import { toPaise } from '../../utils/split-amounts.util';
import { expenseDay, inIndia } from '../../utils/day-label.util';
import { GroupExpense } from './group-overview';

export interface Spent {
  amount: number;
  /** What the signed-in person's shares add up to. Undefined with an older API */
  share?: number;
  /** The largest first. Empty with an older API */
  categories: { category: ExpenseCategory; name: string; amount: number }[];
}

export interface Spending {
  /** The one asked for, or the first one if that is later by now. Without: this year, or the last one with an expense if this one has none yet */
  year: number;
  /** Of the oldest expense */
  firstYear: number;
  thisYear: number;
  /** This month, or the last one before it with spending; 0 to 11, like the index in `months` and `highest` */
  latest: number;
  months: Spent[];
  wholeYear: Spent;
  /** The month with the largest amount, null if nothing was spent */
  highest: number | null;
}

/** What the group spent in each month of a year, in Indian time. Payments between members are not spending. */
export function spendingOf(expenses: GroupExpense[], now = Date.now(), asked?: number): Spending {
  const today = inIndia(now);
  const thisYear = today.getUTCFullYear();
  const years = expenses.map(expense => +expenseDay(expense).slice(0, 4)).filter(year => year && year <= thisYear); // 0 without a day
  const firstYear = years.reduce((first, year) => Math.min(first, year), thisYear);
  const year = asked ? Math.max(asked, firstYear) : years.reduce((last, year) => Math.max(last, year), 0) || thisYear;
  const thisMonth = year === thisYear ? today.getUTCMonth() : 11;
  const byMonth = Array.from({ length: 12 }, (): GroupExpense[] => []);
  for (const expense of expenses) {
    const [expenseYear, month] = expenseDay(expense).split('-').map(Number);
    if (expenseYear === year) byMonth[month - 1].push(expense);
  }
  const sharesKnown = expenses.every(expense => expense.yourShare != null);
  const months = byMonth.map(list => spent(list, sharesKnown));
  const latest = months.map((month, index) => index <= thisMonth && month.amount > 0).lastIndexOf(true);
  const most = Math.max(...months.map(month => month.amount));
  return {
    year, firstYear, thisYear, latest: latest < 0 ? thisMonth : latest, months, wholeYear: spent(byMonth.flat(), sharesKnown),
    highest: most ? months.findIndex(month => month.amount === most) : null
  };
}

export const sumOf = (amounts: number[]) => amounts.reduce((sum, amount) => sum + toPaise(amount), 0) / 100;

function spent(expenses: GroupExpense[], sharesKnown: boolean): Spent {
  const paise = new Map<ExpenseCategory, number>();
  for (const { category, amount } of expenses) {
    if (category == null) continue;
    const known = ExpenseCategory[category] ? category : ExpenseCategory.Other; // a newer API may have more
    paise.set(known, (paise.get(known) ?? 0) + toPaise(amount));
  }
  return {
    amount: sumOf(expenses.map(expense => expense.amount)),
    share: sharesKnown ? sumOf(expenses.map(expense => expense.yourShare!)) : undefined,
    categories: [...paise].map(([category, sum]) => ({ category, name: ExpenseCategory[category], amount: sum / 100 }))
      .sort((a, b) => b.amount - a.amount)
  };
}

/** Above a bar: ₹960, ₹12.4k, ₹1.2L, ₹3Cr, or $124k and $1.2M. There is no room for a code like AED. */
export function shortMoney(amount: number, currency: string | undefined): string {
  const [unit, sign] = (currency ?? RUPEES) === RUPEES
    ? amount >= 9_995_000 ? [10_000_000, 'Cr'] : amount >= 99_950 ? [100_000, 'L'] : amount >= 999.5 ? [1000, 'k'] : [1, '']
    : amount >= 999_950 ? [1_000_000, 'M'] : amount >= 999.5 ? [1000, 'k'] : [1, ''];
  const symbol = currencySymbol(currency);
  return (symbol.length > 1 ? '' : symbol) + +(amount / unit).toFixed(sign ? 1 : 0) + sign;
}

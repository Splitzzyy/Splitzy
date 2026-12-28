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
  year: number;
  /** 0 to 11, like the index in `months` and `highest` */
  thisMonth: number;
  months: Spent[];
  wholeYear: Spent;
  /** The month with the largest amount, null if nothing was spent */
  highest: number | null;
}

/** What the group spent in each month of this year, in Indian time. Payments between members are not spending. */
export function spendingOf(expenses: GroupExpense[], now = Date.now()): Spending {
  const today = inIndia(now);
  const year = today.getUTCFullYear();
  const byMonth = Array.from({ length: 12 }, (): GroupExpense[] => []);
  for (const expense of expenses) {
    const [expenseYear, month] = expenseDay(expense).split('-').map(Number);
    if (expenseYear === year) byMonth[month - 1].push(expense);
  }
  const sharesKnown = expenses.every(expense => expense.yourShare != null);
  const months = byMonth.map(list => spent(list, sharesKnown));
  const most = Math.max(...months.map(month => month.amount));
  return {
    year, thisMonth: today.getUTCMonth(), months, wholeYear: spent(byMonth.flat(), sharesKnown),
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

/** Above a bar: ₹960, ₹12.4k, ₹1.2L, ₹3Cr */
export function shortMoney(amount: number): string {
  const [unit, sign] = amount >= 9_995_000 ? [10_000_000, 'Cr'] : amount >= 99_950 ? [100_000, 'L'] : amount >= 999.5 ? [1000, 'k'] : [1, ''];
  return '₹' + +(amount / unit).toFixed(sign ? 1 : 0) + sign;
}

import { ExpenseCategory } from '../../splitz.model';
import { GroupExpense } from './group-overview';
import { shortMoney, spendingOf } from './spending';

describe('spendingOf', () => {
  const NOW = Date.parse('2026-12-24T12:00:00+05:30');
  /** The server's format: UTC without Z */
  const utc = (time: string) => new Date(time).toISOString().slice(0, -1);
  const expense = (day: string, amount: number, category?: ExpenseCategory, yourShare?: number): GroupExpense =>
    ({ expenseId: 1, name: 'x', paidBy: 'Riya', youOwe: 0, youLent: 0, amount, category, yourShare, createdAt: utc(day.includes('T') ? day : day + 'T12:00:00+05:30') });
  const amounts = (expenses: GroupExpense[], now = NOW) => spendingOf(expenses, now).months.map(month => month.amount);
  const only = (month: number, amount: number) => Array.from({ length: 12 }, (_, i) => i === month ? amount : 0);

  it('no expenses: twelve empty months and no highest one', () => {
    expect(spendingOf([], NOW)).toEqual({
      year: 2026, firstYear: 2026, thisYear: 2026, latest: 11, highest: null,
      months: Array(12).fill({ amount: 0, share: 0, categories: [] }), wholeYear: { amount: 0, share: 0, categories: [] }
    });
  });

  it('adds up one month exactly to the paisa', () => {
    const list = [expense('2026-12-01', 0.1), expense('2026-12-31', 0.2), expense('2026-12-12', 100000000)];
    expect(amounts(list)).toEqual(only(11, 100000000.3));
    expect(spendingOf(list, NOW).highest).toBe(11);
  });

  it('knows January, the highest month and the whole year', () => {
    const list = [expense('2026-01-05', 40), expense('2026-10-05', 90), expense('2026-12-05', 90)];
    const { months, highest, wholeYear, latest } = spendingOf(list, Date.parse('2026-01-20T12:00:00+05:30'));
    expect([months[0].amount, highest, wholeYear.amount, latest]).toEqual([40, 9, 220, 0]);
  });

  it('starts with the last month with spending, of the last year with some', () => {
    const start = (expenses: GroupExpense[], now: string) => {
      const { year, latest } = spendingOf(expenses, Date.parse(now + 'T12:00:00+05:30'));
      return [year, latest];
    };
    const december = expense('2026-12-31', 800);
    expect(start([december], '2027-01-01')).toEqual([2026, 11]);
    expect(start([expense('2024-03-05', 1), expense('2025-03-05', 1)], '2027-01-01')).withContext('more than a year ago').toEqual([2025, 2]);
    expect(start([december, expense('2027-01-01', 1)], '2027-01-01')).toEqual([2027, 0]);
    expect(start([december], '2026-12-31')).toEqual([2026, 11]);
    expect(start([expense('2026-10-05', 1), expense('2026-03-05', 1)], '2026-12-24')).withContext('not in this month').toEqual([2026, 9]);
    expect(start([], '2027-01-01')).toEqual([2027, 0]);
  });

  it('gives the year that is asked for, and knows the first one', () => {
    const list = [expense('2024-03-05', 7), expense('2024-08-05', 5), expense('2026-12-05', 9)];
    const asked = (year?: number) => {
      const { year: shown, firstYear, latest, highest, wholeYear } = spendingOf(list, NOW, year);
      return [shown, firstYear, latest, highest, wholeYear.amount];
    };
    expect(asked()).toEqual([2026, 2024, 11, 11, 9]);
    expect(asked(2024)).toEqual([2024, 2024, 7, 2, 12]);
    expect(asked(2025)).withContext('nothing in it').toEqual([2025, 2024, 11, null, 0]);
    expect(asked(2023)).withContext('its expenses were deleted').toEqual([2024, 2024, 7, 2, 12]);
  });

  it('an expense without a day is in no year', () => {
    const { year, firstYear, wholeYear } = spendingOf([{ ...expense('2026-12-05', 9), createdAt: null as unknown as string }, expense('2026-12-05', 7)], NOW);
    expect([year, firstYear, wholeYear.amount]).toEqual([2026, 2026, 7]);
  });

  it('goes by the Indian calendar at the turn of the year', () => {
    const list = [expense('2025-12-31T23:50:00+05:30', 1), expense('2026-01-01T00:10:00+05:30', 2)];
    expect(amounts(list)).toEqual(only(0, 2));
    expect(amounts(list, Date.parse('2025-12-31T23:55:00+05:30'))).toEqual(only(11, 1));
    expect(amounts(list, Date.parse('2026-01-01T00:05:00+05:30'))).toEqual(only(0, 2));
  });

  it('goes by the date of the expense, whatever day it was entered', () => {
    const dated = (expenseDate: string, amount: number) => ({ ...expense('2026-12-24', amount), expenseDate });
    expect(amounts([dated('2026-03-01', 1), dated('2026-02-28', 2), dated('2026-01-01', 4), dated('2025-12-31', 8), dated('2027-01-01', 16)]))
      .toEqual([4, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
  });

  it('goes by the Indian calendar at the turn of a month', () => {
    expect(amounts([expense('2026-10-31T23:50:00+05:30', 1), expense('2026-11-01T00:10:00+05:30', 2)])).toEqual([0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 0]);
  });

  it("leaves out last year's expenses, also from the share and the categories", () => {
    const { wholeYear } = spendingOf([expense('2025-12-20', 500, 1, 250), expense('2026-12-20', 7, 2, 3)], NOW);
    expect(wholeYear).toEqual({ amount: 7, share: 3, categories: [{ category: 2, name: 'Travel', amount: 7 }] });
  });

  it('gives the categories and your share of each month, the largest first', () => {
    const { months, wholeYear } = spendingOf([
      expense('2026-11-20', 1000, 1, 1000), expense('2026-12-20', 10, 8, 0), expense('2026-12-20', 20.5, 1, 5.25), expense('2026-12-21', 20, 8, 4)
    ], NOW);
    expect(months[11]).toEqual({
      amount: 50.5, share: 9.25, categories: [{ category: 8, name: 'Transportation', amount: 30 }, { category: 1, name: 'Food', amount: 20.5 }]
    });
    expect(wholeYear.categories.map(c => [c.name, c.amount])).toEqual([['Food', 1020.5], ['Transportation', 30]]);
  });

  it('older API without category and share: only the amounts', () => {
    expect(spendingOf([expense('2026-12-20', 10)], NOW).months[11]).toEqual({ amount: 10, share: undefined, categories: [] });
    expect(spendingOf([expense('2026-12-20', 10)], NOW).months[3].share).toBeUndefined();
  });

  it('counts a category it does not know as Other', () => {
    expect(spendingOf([expense('2026-12-20', 10, 99 as ExpenseCategory, 1), expense('2026-12-20', 5, ExpenseCategory.Other, 1)], NOW).months[11].categories)
      .toEqual([{ category: ExpenseCategory.Other, name: 'Other', amount: 15 }]);
  });

  it('writes short amounts', () => {
    expect([0.4, 960, 999.6, 1000, 6541.5, 12400, 99949, 99999, 123456, 9994999, 9995000].map(amount => shortMoney(amount, undefined)))
      .toEqual(['₹0', '₹960', '₹1k', '₹1k', '₹6.5k', '₹12.4k', '₹99.9k', '₹1L', '₹1.2L', '₹99.9L', '₹1Cr']);
    expect([960, 12400, 123456, 999949, 999950, 9995000].map(amount => shortMoney(amount, 'USD'))).toEqual(['$960', '$12.4k', '$123.5k', '$999.9k', '$1M', '$10M']);
    expect(shortMoney(12400, 'AED')).toBe('12.4k');
  });
});

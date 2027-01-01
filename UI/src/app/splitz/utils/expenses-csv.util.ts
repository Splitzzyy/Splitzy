import { RUPEES } from '../../shared/money.pipe';
import { expenseDay } from './day-label.util';

/** What the export reads of an expense in GetGroupOverview. */
export interface ExportedExpense {
  createdAt: string;
  expenseDate?: string | null;
  name: string;
  amount: number;
  paidBy: string;
  payerCount?: number;
  youOwe?: number;
  youLent?: number;
}

/** Quoted. A text that starts like a formula gets a ' in front, so that Excel shows it and doesn't run it. */
const text = (value: string | null | undefined) =>
  `"${(value ?? '').replace(/^(?=\s*[=+\-@＝＋－＠])/, "'").replace(/"/g, '""')}"`;

/** The primary payer, plus how many others paid */
const paidBy = ({ paidBy, payerCount = 1 }: ExportedExpense) => (paidBy || '') + (payerCount > 1 ? ` +${payerCount - 1}` : '');

/** The expenses of a group as a CSV file for Excel. */
export function expensesCsv(expenses: ExportedExpense[], currency = RUPEES): string {
  const rows = expenses.map(expense => [
    expenseDay(expense).replace(/^(\d+)-0?(\d+)-0?(\d+)$/, '$3/$2/$1'), // 5/12/2026
    text(expense.name), expense.amount, text(paidBy(expense)), expense.youOwe, expense.youLent, currency
  ].join(','));
  // BOM: without it Excel reads the UTF-8 file as ANSI and garbles non-ASCII names
  return '\uFEFF' + ['Date,Expense Name,Amount,Paid By,You Owe,You Lent,Currency', ...rows].join('\n');
}

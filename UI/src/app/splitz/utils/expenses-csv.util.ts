import { serverTime } from './day-label.util';

/** What the export reads of an expense in GetGroupOverview. */
export interface ExportedExpense {
  createdAt: string;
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

/** The expenses as a CSV file for Excel. */
export function expensesCsv(expenses: ExportedExpense[]): string {
  const rows = expenses.map(expense => [
    new Date(serverTime(expense.createdAt)).toLocaleDateString('en-IN', { timeZone: 'Asia/Kolkata' }),
    text(expense.name), expense.amount, text(paidBy(expense)), expense.youOwe, expense.youLent
  ].join(','));
  // BOM: without it Excel reads the UTF-8 file as ANSI and garbles non-ASCII names
  return '\uFEFF' + ['Date,Expense Name,Amount,Paid By,You Owe,You Lent', ...rows].join('\n');
}

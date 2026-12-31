import { MoneyPipe } from '../../../shared/money.pipe';
import { ActivityRow } from '../../recentactivity/activity-rows';
import { GroupExpense, GroupOverview } from './group-overview';
import { dayInIndia, expenseDay, fullDay, serverTime } from '../../utils/day-label.util';

const money = (amount: number) => new MoneyPipe().transform(amount);

/** For app-activity-row. The second line says who paid, not the group; `day` is a date like 2026-12-12 */
export type GroupRow = ActivityRow & {
  createdAt: string;
  /** What the search looks through: the texts of the row, also the name that it calls "You", and the amount */
  search: string;
};

/** The same for a row and for what is typed: commas don't matter, so 12400 finds ₹12,400.00 */
export const searchable = (text: string) => text.toLowerCase().replaceAll(',', '');

/** Expenses and payments of a group: the newest day first, within a day the one entered last. */
export function groupRows({ expenses, settlements, members }: GroupOverview, me: number): GroupRow[] {
  const myName = members.find(member => member.memberId === me)?.memberName;
  // The API sends only the payer's name. With two people of that name it can't be "You".
  const mine = members.filter(member => member.memberName === myName).length === 1 ? myName : undefined;

  const nameOf = (id: number, name: string) => id === me ? 'You' : name;

  const rows = [
    ...expenses.map((expense): GroupRow => ({
      key: `expense ${expense.expenseId}`, kind: 'expense', day: expenseDay(expense), createdAt: expense.createdAt, expenseId: expense.expenseId,
      category: expense.category, text: expense.name, color: 'text-ink', search: expense.paidBy,
      groupName: `${expense.paidBy === mine ? 'You' : expense.paidBy}${expense.payerCount! > 1 ? ` +${expense.payerCount! - 1}` : ''} paid ${money(expense.amount)}`,
      ...share(expense)
    })),
    ...settlements.map((payment): GroupRow => ({
      key: `payment ${payment.settlementId}`, kind: 'payment', day: dayInIndia(serverTime(payment.createdAt)), createdAt: payment.createdAt, category: 'payment',
      text: `${payment.paidByUserId === me ? 'You' : payment.paidByName} paid ${payment.paidToUserId === me ? 'you' : payment.paidToName}`,
      payment: {
        settlementId: payment.settlementId, day: fullDay(payment.createdAt),
        from: nameOf(payment.paidByUserId, payment.paidByName), to: nameOf(payment.paidToUserId, payment.paidToName),
        recordedBy: payment.recordedByUserId && payment.recordedByName ? nameOf(payment.recordedByUserId, payment.recordedByName) : undefined
      },
      groupName: 'Payment', amount: payment.amount, color: 'text-mute', search: `${payment.paidByName} ${payment.paidToName} ${money(payment.amount)}`
    }))
  ];
  return rows.map(row => ({ row, time: serverTime(row.createdAt) || 0 })) // without a time: last, as GetGroupOverview has it
    .sort((a, b) => a.row.day === b.row.day ? b.time - a.time : a.row.day < b.row.day ? 1 : -1)
    .map(({ row }) => ({ ...row, search: searchable(`${row.text} ${row.groupName} ${row.search}`) }));
}

/** What the expense means for the person, nothing when they aren't part of it. */
function share({ youOwe, youLent, yourShare }: GroupExpense): Partial<GroupRow> {
  if (youLent) return { label: 'You lent', amount: youLent, color: 'text-get' };
  if (yourShare) return { label: 'Your share', amount: yourShare, color: 'text-owe' };
  // An older API sends only the share minus what the person paid themselves
  return yourShare == null && youOwe ? { label: 'You borrowed', amount: youOwe, color: 'text-owe' } : {};
}

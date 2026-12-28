import { MoneyPipe } from '../../shared/money.pipe';
import { ExpenseCategory, ExpenseEvent } from '../splitz.model';
import { dayLabel, plainDayLabel, serverTime } from '../utils/day-label.util';

export interface HistoryRow {
  id: number;
  title: string;
  /** For machines; missing when the API has no time */
  time?: string;
  day: string;
  lines: string[];
}

const clock = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', hour: 'numeric', minute: '2-digit', hour12: true });
const money = (amount: number | null) => new MoneyPipe().transform(amount);

/** An event of GET /api/Expense/{id}/history as text. */
export function historyRow(event: ExpenseEvent, me: number): HistoryRow {
  const time = serverTime(event.createdAt);
  return {
    id: event.id,
    title: `${event.user.userId === me ? 'You' : event.user.userName || 'Someone'} ${event.type === 'updated' ? 'edited' : event.type} this`,
    time: time > 0 ? new Date(time).toISOString() : undefined,
    day: time > 0 ? `${dayLabel(event.createdAt)}, ${clock.format(time)}` : '',
    lines: event.type === 'updated' && event.changes ? changes(event.changes, me) : state(event, me)
  };
}

/** With the year and never "Today": next to another day that reads better */
const fullDay = (day: string | null) => day ? plainDayLabel(day, 0) : 'unknown';

const nameOf = (person: { userId: number; userName: string | null }, me: number) => person.userId === me ? 'you' : person.userName || 'someone';

function state({ type, name, amount, details }: ExpenseEvent, me: number): string[] {
  const lines = [[name, money(amount), details?.category && ExpenseCategory[details.category]].filter(Boolean).join(', ')];
  if (details) {
    const { payers, shares } = details;
    const list = (people: typeof payers) => people.map(person => `${nameOf(person, me)} ${money(person.amount)}`).join(', ');
    lines.push(`Paid by ${payers.length === 1 ? nameOf(payers[0], me) : list(payers)}`,
      `Split between ${shares.length} ${shares.length === 1 ? 'person' : 'people'}: ${list(shares)}`);
  }
  if (type === 'updated') lines.push("What changed wasn't recorded");
  return lines;
}

function changes({ name, amount, category, paidBy, payers, shares, expenseDate, note }: NonNullable<ExpenseEvent['changes']>, me: number): string[] {
  const lines: string[] = [];
  if (name) lines.push(`Name: "${name.from}" to "${name.to}"`);
  if (amount) lines.push(`Total: ${money(amount.from)} to ${money(amount.to)}`);
  if (category) lines.push(`Category: ${ExpenseCategory[category.from] ?? 'unknown'} to ${ExpenseCategory[category.to] ?? 'unknown'}`);
  if (expenseDate) lines.push(`Date: ${fullDay(expenseDate.from)} to ${fullDay(expenseDate.to)}`);
  if (note) lines.push(`Note ${note}`);
  // Otherwise the lines of the payers say it
  if (paidBy && !payers.length) lines.push(`Main payer: ${nameOf(paidBy.from, me)} to ${nameOf(paidBy.to, me)}`);

  for (const [people, words] of [
    [payers, { gone: 'No longer paying', added: 'Now paying', yours: 'You paid', changed: ' paid' }],
    [shares, { gone: 'No longer in the split', added: 'Added to the split', yours: 'Your share', changed: "'s share" }]
  ] as const)
    for (const { from, to, ...person } of people)
      lines.push(to == null ? `${words.gone}: ${nameOf(person, me)} (was ${money(from)})`
        : from == null ? `${words.added}: ${nameOf(person, me)}, ${money(to)}`
          : `${person.userId === me ? words.yours : (person.userName || 'Someone') + words.changed}: ${money(from)} to ${money(to)}`);
  return lines.length ? lines : ['No changes'];
}

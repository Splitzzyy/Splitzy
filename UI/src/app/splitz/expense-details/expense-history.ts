import { MoneyPipe } from '../../shared/money.pipe';
import { Look } from '../../shared/tile.component';
import { ExpenseCategory, ExpenseEvent, PartChange } from '../splitz.model';
import { dayLabel, plainDayLabel, serverTime } from '../utils/day-label.util';

/** "Total: ₹800.00 to ₹900.00", "Category: Food", or only a label: "Note added" */
export interface HistoryLine {
  label: string;
  from?: string;
  to?: string;
  /** `to` is a list of people with amounts */
  list?: boolean;
  /** Too many people to show them at once */
  more?: HistoryLine[];
}
/** More people than this are folded */
const MANY = 5;

export interface HistoryRow {
  id: number;
  title: string;
  look: Look;
  /** For machines; missing when the API has no time */
  time?: string;
  day: string;
  lines: HistoryLine[];
}

const LOOKS: Record<string, Look> = {
  added: { icon: 'plus', colors: 'bg-get-bg text-get' },
  updated: { icon: 'pencil', colors: 'bg-transport-bg text-transport' },
  deleted: { icon: 'trash-2', colors: 'bg-err-bg text-err' },
  restored: { icon: 'refresh-cw', colors: 'bg-travel-bg text-travel' }
};

const clock = new Intl.DateTimeFormat('en-IN', { timeZone: 'Asia/Kolkata', hour: 'numeric', minute: '2-digit', hour12: true });
type Money = (amount: number | null) => string;

/** An event of GET /api/Expense/{id}/history as text. */
export function historyRow(event: ExpenseEvent, me: number, currency: string | undefined): HistoryRow {
  const money: Money = amount => new MoneyPipe().transform(amount, currency);
  const time = serverTime(event.createdAt);
  return {
    id: event.id,
    title: `${event.user.userId === me ? 'You' : event.user.userName || 'Someone'} ${event.type === 'updated' ? 'edited' : event.type} this`,
    look: LOOKS[event.type] ?? { icon: 'info', colors: 'bg-tint text-on-tint' },
    time: time > 0 ? new Date(time).toISOString() : undefined,
    day: time > 0 ? `${dayLabel(event.createdAt)}, ${clock.format(time)}` : '',
    lines: event.type === 'updated' && event.changes ? changes(event.changes, me, money) : state(event, me, money)
  };
}

/** With the year and never "Today": next to another day that reads better */
const fullDay = (day: string | null) => day ? plainDayLabel(day, 0) : 'unknown';

const nameOf = (person: { userId: number; userName: string | null }, me: number) => person.userId === me ? 'you' : person.userName || 'someone';

function state({ type, name, amount, details }: ExpenseEvent, me: number, money: Money): HistoryLine[] {
  const lines: HistoryLine[] = [{ label: name, to: money(amount) }];
  if (details) {
    const { payers, shares } = details;
    const category = ExpenseCategory[details.category];
    if (category) lines.push({ label: 'Category', to: category });
    const list = (people: typeof payers) => people.map(person => `${nameOf(person, me)}\u00a0${money(person.amount)}`).join(', ');
    lines.push({ label: 'Paid by', to: payers.length === 1 ? nameOf(payers[0], me) : list(payers), list: payers.length > 1 },
      {
        label: `Split between ${shares.length} ${shares.length === 1 ? 'person' : 'people'}`,
        ...(shares.length > MANY ? { more: shares.map(person => ({ label: person.userId === me ? 'You' : person.userName || 'Someone', to: money(person.amount) })) }
          : { to: list(shares), list: true })
      });
  }
  if (type === 'updated') lines.push({ label: "What changed wasn't recorded" });
  return lines;
}

function changes({ name, amount, category, paidBy, payers, shares, expenseDate, note }: NonNullable<ExpenseEvent['changes']>, me: number, money: Money): HistoryLine[] {
  const lines: HistoryLine[] = [];
  const add = <T>(label: string, change: { from: T; to: T } | null | undefined, text: (value: T) => string) => {
    if (change) lines.push({ label, from: text(change.from), to: text(change.to) });
  };
  add('Name', name, value => `"${value}"`);
  add('Total', amount, money);
  add('Category', category, value => ExpenseCategory[value] ?? 'unknown');
  add('Date', expenseDate, fullDay);
  if (note) lines.push({ label: `Note ${note}` });
  // Otherwise the lines of the payers say it
  if (!payers.length) add('Main payer', paidBy, person => nameOf(person, me));

  for (const [people, words] of [
    [payers, { many: 'Payments', gone: 'No longer paying', added: 'Now paying', yours: 'You paid', changed: ' paid' }],
    [shares, { many: 'Shares', gone: 'No longer in the split', added: 'Added to the split', yours: 'Your share', changed: "'s share" }]
  ] as const) {
    const line = ({ from, to, ...person }: PartChange): HistoryLine =>
      to == null ? { label: words.gone, to: `${nameOf(person, me)} (was ${money(from)})` }
        : from == null ? { label: words.added, to: `${nameOf(person, me)}, ${money(to)}` }
          : { label: person.userId === me ? words.yours : (person.userName || 'Someone') + words.changed, from: money(from), to: money(to) };
    const others = people.filter(person => person.userId !== me);
    if (others.length <= MANY) lines.push(...people.map(line));
    else lines.push(...people.filter(person => person.userId === me).map(line), { label: `${words.many} of ${others.length} ${others.length < people.length ? 'other ' : ''}people`, more: others.map(line) });
  }
  return lines.length ? lines : [{ label: 'No changes' }];
}

import { IconName } from '../../shared/icons';
import { MoneyPipe } from '../../shared/money.pipe';
import { ActivityItem, ExpenseCategory } from '../splitz.model';
import { dayLabel, fullDay, plainDayLabel } from '../utils/day-label.util';

/** Of a recorded payment, for app-payment-details. A name can be "You". */
export interface Payment {
  settlementId: number;
  from: string;
  to: string;
  /** Not known for older payments */
  recordedBy?: string;
  /** Like "Thu 31 Dec 2026", empty when not known */
  day: string;
}

/** One line of the Activity page. Missing from an older API or not known: left out. */
export interface ActivityRow {
  key: string;
  day: string;
  /** For the filters: people joining or leaving, and what happened to a group itself, are only under All */
  kind: 'expense' | 'payment' | 'other';
  text: string;
  /** What an edit changed, or until when a group can be restored */
  note?: string;
  /** "Riya paid", shown before the group where there is room: the API names the payer, not who added it */
  paid?: string;
  groupId?: number;
  /** Empty when the text names it already */
  groupName: string;
  category?: ExpenseCategory | 'payment';
  icon?: IconName;
  label?: string;
  amount?: number;
  /** Of the group */
  currency?: string;
  /** What the expense means for the person: 1 lent, green with a plus; -1 their share, red with a minus, also of what they paid themselves */
  sign?: 1 | -1;
  /** The row opens it */
  expenseId?: number;
  /** The row opens it */
  payment?: Payment;
  /** It opens an expense that is deleted */
  deleted?: boolean;
  /** A deleted group that the person can bring back */
  restorable?: { groupId: number; name: string };
  /** Of a deletion, also when the expense was restored since */
  deletion?: boolean;
}

/** What the row opens, as it is in the address of Activity: "expense=23" or "payment=5" */
export const target = ({ payment, expenseId }: Pick<ActivityRow, 'payment' | 'expenseId'>) =>
  payment ? `payment=${payment.settlementId}` : expenseId ? `expense=${expenseId}` : undefined;
/** The buttons of all rows that open this */
export const targetSelector = (target: string) => `[data-${target.replace('=', '="')}"]`;

/** With the kind: an expense and the log of a deleted one can have the same id and time */
export const rowKey = ({ action, logId, settlementId, expenseId, createdAt }: ActivityItem) =>
  [logId ? 'log' : settlementId ? 'payment' : 'expense', action, logId ?? settlementId ?? expenseId, createdAt].join(' ');

export function activityRows(items: ActivityItem[], now = Date.now()): ActivityRow[] {
  return items.map(item => ({
    key: rowKey(item),
    day: dayLabel(item.createdAt, now) || 'No date',
    groupId: item.groupId ?? undefined,
    groupName: item.groupName,
    currency: item.currency,
    category: item.category ?? undefined,
    expenseId: item.expenseId ?? item.deletedExpenseId ?? undefined,
    deleted: !item.expenseId && !!item.deletedExpenseId,
    ...content(item)
  }));
}

function content(item: ActivityItem): Partial<ActivityRow> & Pick<ActivityRow, 'kind' | 'text'> {
  const { actor, action, expenseName: what, groupName, impact, deletedGroupId, restoreUntil } = item;
  if (item.logType === 'DeleteGroup') return {
    kind: 'other', text: `${actor} deleted the group "${what}"`, groupName: '', icon: 'trash-2',
    ...deletedGroupId && restoreUntil && { note: `Can be restored until ${fullDay(restoreUntil)}`, restorable: { groupId: deletedGroupId, name: what } }
  };
  if (item.logType === 'RestoreGroup') return { kind: 'other', text: `${actor} restored the group "${what}"`, groupName: '', icon: 'refresh-cw' };
  switch (action) {
    case 'added':
      // "info" is the log of an expense that is gone, or older than the ones an older API sends
      return impact.type === 'info' ? { kind: 'expense', text: `${actor} added "${what}"` }
        : { kind: 'expense', text: what, paid: `${actor} paid`, ...share(item), ...original(item) };
    case 'updated': return item.logType === 'ChangeCurrency' ? { kind: 'other', text: `${actor} changed ${what}`, icon: 'pencil' } : { kind: 'expense', text: `${actor} edited "${what}"`, note: note(item) };
    case 'deleted': return { kind: 'expense', text: `${actor} deleted "${what}"`, icon: 'trash-2', deletion: true };
    case 'restored': return { kind: 'expense', text: `${actor} restored "${what}"` };
    case 'settleup': {
      const to = item.paidToName === 'You' ? 'you' : item.paidToName;
      return { kind: 'payment', text: to ? `${actor} paid ${to}` : `${actor} paid`, category: 'payment', amount: impact.amount, payment: payment(item) };
    }
    case 'joined': return { kind: 'other', text: `${actor} joined ${groupName} ${what}`, groupName: '', icon: 'user-plus' };
    case 'left': return { kind: 'other', text: `${actor} left ${groupName}`, groupName: '', icon: 'log-out' };
    case 'removed':
      return item.logType === 'UndoSettleUp' ? { kind: 'payment', text: `${actor} removed ${what}`, category: 'payment' }
        : { kind: 'other', text: `${actor} removed ${what} from ${groupName}`, groupName: '', icon: 'users' };
    case 'renamed': return { kind: 'other', text: `${actor} renamed ${what}`, icon: 'pencil' };
    default: return { kind: 'other', text: [actor, action, what].filter(Boolean).join(' '), icon: 'activity' };
  }
}

/** An older API doesn't say which one it is, or who was paid: then there is nothing to open */
function payment({ settlementId, actor, paidToName, recordedByName, createdAt }: ActivityItem): Payment | undefined {
  return settlementId && paidToName ? { settlementId, from: actor, to: paidToName, recordedBy: recordedByName ?? undefined, day: fullDay(createdAt) } : undefined;
}

/** An expense edited since is shown as it was added, with nothing of today: the edits have rows of their own */
function original({ original }: ActivityItem): Partial<ActivityRow> {
  if (!original) return {};
  const { name, amount, category, paidBy, yourShare, impact } = original;
  const known = { text: name, category: category ?? undefined, paid: undefined, label: undefined, amount: undefined, sign: undefined };
  return impact ? { ...known, paid: `${paidBy} paid`, ...share({ impact, yourShare }) }
    : { ...known, label: 'Total', amount: amount ?? undefined };
}

const list = new Intl.ListFormat('en-GB');

function note({ changes, currency }: ActivityItem): string | undefined {
  if (!changes) return undefined;
  const { name, amount, category, payers, shares, added, addedCount, removed, removedCount, expenseDate, note } = changes;
  const money = (value: number) => new MoneyPipe().transform(value, currency);
  const people = (names: string[], count: number) => {
    const others = count - names.length;
    return list.format([...names.map(who => who === 'You' ? 'you' : who), ...others > 0 ? [`${others} other${others === 1 ? '' : 's'}`] : []]);
  };
  const parts: string[] = [];
  if (name) parts.push(`Name was "${name.from}"`);
  if (amount) parts.push(`${money(amount.from)} to ${money(amount.to)}`);
  if (category) {
    const [from, to] = [ExpenseCategory[category.from], ExpenseCategory[category.to]];
    parts.push(!to ? 'Category changed' : from ? `${from} to ${to}` : `Now ${to}`);
  }
  if (addedCount) parts.push(`Added ${people(added, addedCount)}`);
  if (removedCount) parts.push(`Removed ${people(removed, removedCount)}`);
  if (expenseDate?.to) parts.push(`Date is now ${plainDayLabel(expenseDate.to, 0)}`);
  if (note) parts.push(`Note ${note}`);
  // Usually only follow from the others
  if (!parts.length && payers) parts.push('Payers changed');
  if (!parts.length && shares) parts.push('Shares changed');
  return parts.join('. ') || 'No changes';
}

/** What the expense means for the person, nothing when they aren't part of it */
function share({ impact, yourShare }: Pick<ActivityItem, 'impact' | 'yourShare'>): Partial<ActivityRow> {
  if (impact.type === 'get_back' && impact.amount) return { label: 'You lent', amount: impact.amount, sign: 1 };
  if (yourShare) return { label: 'Your share', amount: yourShare, sign: -1 };
  // An older API sends only the share minus what the person paid themselves
  if (yourShare == null && impact.amount) return { label: 'You borrowed', amount: impact.amount, sign: -1 };
  return {};
}

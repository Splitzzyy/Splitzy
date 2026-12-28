import { IconName } from '../../shared/icons';
import { ActivityItem, ExpenseCategory } from '../splitz.model';
import { dayLabel } from '../utils/day-label.util';

/** One line of the Activity page. Missing from an older API or not known: left out. */
export interface ActivityRow {
  key: string;
  day: string;
  /** For the filters: people joining or leaving, and a renamed group, are only under All */
  kind: 'expense' | 'payment' | 'other';
  text: string;
  /** "Riya paid", shown before the group where there is room: the API names the payer, not who added it */
  paid?: string;
  groupId?: number;
  /** Empty when the text names it already */
  groupName: string;
  category?: ExpenseCategory | 'payment';
  icon?: IconName;
  label?: string;
  amount?: number;
  color: string;
  /** The row opens it */
  expenseId?: number;
}

export function activityRows(items: ActivityItem[], now = Date.now()): ActivityRow[] {
  return items.map(item => ({
    key: [item.action, item.logId ?? item.settlementId ?? item.expenseId, item.createdAt].join(' '),
    day: dayLabel(item.createdAt, now) || 'No date',
    groupId: item.groupId ?? undefined,
    groupName: item.groupName,
    category: item.category ?? undefined,
    expenseId: item.expenseId ?? undefined,
    color: 'text-ink',
    ...content(item)
  }));
}

function content(item: ActivityItem): Partial<ActivityRow> & Pick<ActivityRow, 'kind' | 'text'> {
  const { actor, action, expenseName: what, groupName, impact } = item;
  switch (action) {
    case 'added':
      // "info" is the log of an expense that is gone, or older than the ones an older API sends
      return impact.type === 'info' ? { kind: 'expense', text: `${actor} added "${what}"` }
        : { kind: 'expense', text: what, paid: `${actor} paid`, ...share(item) };
    case 'updated': return { kind: 'expense', text: `${actor} edited "${what}"` };
    case 'deleted': return { kind: 'expense', text: `${actor} deleted "${what}"`, icon: 'trash-2' };
    case 'settleup': {
      const to = item.paidToName === 'You' ? 'you' : item.paidToName;
      return { kind: 'payment', text: to ? `${actor} paid ${to}` : `${actor} paid`, category: 'payment', amount: impact.amount, color: 'text-mute' };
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

/** What the expense means for the person, nothing when they aren't part of it */
function share({ impact, yourShare }: ActivityItem): Partial<ActivityRow> {
  if (impact.type === 'get_back' && impact.amount) return { label: 'You lent', amount: impact.amount, color: 'text-get' };
  if (yourShare) return { label: 'Your share', amount: yourShare };
  // An older API sends only the share minus what the person paid themselves
  if (yourShare == null && impact.amount) return { label: 'You borrowed', amount: impact.amount };
  return {};
}

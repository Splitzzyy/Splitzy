import { ActivityItem } from '../splitz.model';
import { ActivityRow, activityRows } from './activity-rows';

describe('activityRows', () => {
  const now = Date.parse('2026-12-23T08:30:00Z');
  const row = (item: Partial<ActivityItem>) => activityRows([{
    actor: 'Riya', action: 'added', expenseName: 'Dinner', groupName: 'Goa trip', createdAt: '2026-12-23T08:00:00',
    impact: { type: 'info', amount: 0 }, groupId: 1, ...item
  }], now)[0];

  for (const [name, item, expected] of [
    ['an expense with a share', { expenseId: 23, category: 1, yourShare: 965, impact: { type: 'owe', amount: 965 } },
      { kind: 'expense', text: 'Dinner', paid: 'Riya paid', groupName: 'Goa trip', label: 'Your share', amount: 965, color: 'text-ink', expenseId: 23, category: 1 }],
    ['an expense paid for others', { actor: 'You', expenseId: 23, yourShare: 100, impact: { type: 'get_back', amount: 9300 } },
      { text: 'Dinner', paid: 'You paid', label: 'You lent', amount: 9300, color: 'text-get' }],
    ['one of several payers who still owes', { expenseId: 23, yourShare: 300, impact: { type: 'owe', amount: 200 } }, { label: 'Your share', amount: 300 }],
    ['an expense only for yourself', { expenseId: 23, yourShare: 50, impact: { type: 'get_back', amount: 0 } }, { label: 'Your share', amount: 50 }],
    ['an expense of others', { expenseId: 23, yourShare: 0, impact: { type: 'get_back', amount: 0 } }, { text: 'Dinner', label: undefined, amount: undefined }],
    ['an older API, you owe', { expenseId: 23, impact: { type: 'owe', amount: 965 } }, { label: 'You borrowed', amount: 965, color: 'text-ink', category: undefined }],
    ['an older API, you lent', { expenseId: 23, impact: { type: 'get_back', amount: 965 } }, { label: 'You lent', amount: 965, color: 'text-get' }],
    ['an older API, nothing for you', { expenseId: 23, impact: { type: 'get_back', amount: 0 } }, { label: undefined, amount: undefined }],
    ['the log of a deleted expense', { expenseId: null }, { kind: 'expense', text: 'Riya added "Dinner"', paid: undefined, expenseId: undefined, amount: undefined }],
    ['an edit', { action: 'updated', expenseId: 23, category: 3 }, { kind: 'expense', text: 'Riya edited "Dinner"', groupName: 'Goa trip', expenseId: 23, category: 3 }],
    ['a deletion', { action: 'deleted', expenseId: null }, { kind: 'expense', text: 'Riya deleted "Dinner"', groupName: 'Goa trip', expenseId: undefined }],
    ['a payment to you', { action: 'settleup', expenseName: 'Paid 1500', paidToName: 'You', settlementId: 4, impact: { type: 'info', amount: 1500 } },
      { kind: 'payment', text: 'Riya paid you', groupName: 'Goa trip', amount: 1500, category: 'payment', label: undefined, expenseId: undefined }],
    ['a payment by you', { actor: 'You', action: 'settleup', paidToName: 'Kabir', impact: { type: 'info', amount: 320 } }, { text: 'You paid Kabir', amount: 320 }],
    ['a payment between others', { actor: 'Dev', action: 'settleup', paidToName: 'Riya' }, { text: 'Dev paid Riya' }],
    ['a payment from an older API', { action: 'settleup', expenseName: 'Paid 1500', impact: { type: 'info', amount: 1500 } }, { kind: 'payment', text: 'Riya paid', amount: 1500 }],
    ['a payment taken back', { action: 'removed', logType: 'UndoSettleUp', expenseName: 'a payment of ₹1,500.00' }, { kind: 'payment', text: 'Riya removed a payment of ₹1,500.00', groupName: 'Goa trip' }],
    ['joining', { actor: 'Bob', action: 'joined', expenseName: 'via link' }, { kind: 'other', text: 'Bob joined Goa trip via link', groupName: '' }],
    ['leaving', { actor: 'You', action: 'left', expenseName: 'the group' }, { kind: 'other', text: 'You left Goa trip', groupName: '' }],
    ['removing someone', { action: 'removed', expenseName: 'Bob' }, { kind: 'other', text: 'Riya removed Bob from Goa trip', groupName: '' }],
    ['removing someone with a name like that', { action: 'removed', logType: 'RemoveMember', expenseName: 'a payment of 5' }, { kind: 'other', text: 'Riya removed a payment of 5 from Goa trip' }],
    ['renaming a group', { action: 'renamed', logType: 'RenameGroup', expenseName: '"Goa" to "Goa trip"' }, { kind: 'other', text: 'Riya renamed "Goa" to "Goa trip"', groupName: 'Goa trip', icon: 'pencil', expenseId: undefined }],
    ['an unknown action', { action: 'mergedgroup', expenseName: 'Goa 2027' }, { kind: 'other', text: 'Riya mergedgroup Goa 2027', groupName: 'Goa trip', expenseId: undefined }],
    ['an unknown action without a text', { action: 'archived', expenseName: '' }, { text: 'Riya archived' }]
  ] as [string, Partial<ActivityItem>, object][]) {
    it(name, () => Object.entries(expected).forEach(([key, value]) =>
      expect(row(item)[key as keyof ActivityRow]).withContext(key).toEqual(value)));
  }

  it('says the day, or that there is none', () => {
    expect(row({ createdAt: '2026-12-22T18:20:00' }).day).toBe('Yesterday');
    expect(row({ createdAt: '0001-01-01T00:00:00' }).day).toBe('No date');
  });
});

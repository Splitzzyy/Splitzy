import { ActivityItem } from '../splitz.model';
import { ActivityRow, activityRows, target, targetSelector } from './activity-rows';

describe('activityRows', () => {
  const now = Date.parse('2026-12-23T08:30:00Z');
  const row = (item: Partial<ActivityItem>) => activityRows([{
    actor: 'Riya', action: 'added', expenseName: 'Dinner', groupName: 'Goa trip', createdAt: '2026-12-23T08:00:00',
    impact: { type: 'info', amount: 0 }, groupId: 1, ...item
  }], now)[0];

  for (const [name, item, expected] of [
    ['an expense with a share', { expenseId: 23, category: 1, yourShare: 965, impact: { type: 'owe', amount: 965 } },
      { kind: 'expense', text: 'Dinner', paid: 'Riya paid', groupName: 'Goa trip', label: 'Your share', amount: 965, sign: -1, expenseId: 23, category: 1 }],
    ['an expense paid for others', { actor: 'You', expenseId: 23, yourShare: 100, impact: { type: 'get_back', amount: 9300 } },
      { text: 'Dinner', paid: 'You paid', label: 'You lent', amount: 9300, sign: 1 }],
    ['one of several payers who still owes', { expenseId: 23, yourShare: 300, impact: { type: 'owe', amount: 200 } }, { label: 'Your share', amount: 300 }],
    ['an expense only for yourself', { expenseId: 23, yourShare: 50, impact: { type: 'get_back', amount: 0 } }, { label: 'Your share', amount: 50 }],
    ['an expense of others', { expenseId: 23, yourShare: 0, impact: { type: 'get_back', amount: 0 } }, { text: 'Dinner', label: undefined, amount: undefined }],
    ['an older API, you owe', { expenseId: 23, impact: { type: 'owe', amount: 965 } }, { label: 'You borrowed', amount: 965, sign: -1, category: undefined }],
    ['an older API, you lent', { expenseId: 23, impact: { type: 'get_back', amount: 965 } }, { label: 'You lent', amount: 965, sign: 1 }],
    ['an older API, nothing for you', { expenseId: 23, impact: { type: 'get_back', amount: 0 } }, { label: undefined, amount: undefined }],
    ['the log of a deleted expense', { expenseId: null }, { kind: 'expense', text: 'Riya added "Dinner"', paid: undefined, expenseId: undefined, amount: undefined }],
    ['an edit', { action: 'updated', expenseId: 23, category: 3 }, { kind: 'expense', text: 'Riya edited "Dinner"', groupName: 'Goa trip', expenseId: 23, category: 3 }],
    ['the row of an edited expense, as it was added', { expenseName: 'Lunch', expenseId: 23, category: 2, yourShare: 450, impact: { type: 'owe', amount: 450 },
      original: { name: 'Dinner', amount: 900, category: 1, paidBy: 'Asha', yourShare: 300, impact: { type: 'owe', amount: 300 } } },
      { kind: 'expense', text: 'Dinner', paid: 'Asha paid', label: 'Your share', amount: 300, category: 1, expenseId: 23 }],
    ['one that you paid when it was added', { expenseId: 23, yourShare: 0, impact: { type: 'get_back', amount: 0 },
      original: { name: 'Dinner', amount: 900, category: 0, paidBy: 'You', yourShare: 300, impact: { type: 'get_back', amount: 600 } } }, { paid: 'You paid', label: 'You lent', amount: 600, category: 0 }],
    ['one that you were not in when it was added', { expenseId: 23, yourShare: 450, impact: { type: 'owe', amount: 450 },
      original: { name: 'Dinner', amount: 900, category: 1, paidBy: 'Asha', yourShare: 0, impact: { type: 'get_back', amount: 0 } } }, { label: undefined, amount: undefined }],
    ['one of which only the name and the total are known: nothing of today', { expenseName: 'Lunch', expenseId: 23, category: 2, yourShare: 450, impact: { type: 'owe', amount: 450 },
      original: { name: 'Dinner', amount: 900, category: null, paidBy: null, yourShare: null, impact: null } },
      { kind: 'expense', text: 'Dinner', paid: undefined, label: 'Total', amount: 900, category: undefined, expenseId: 23 }],
    ['an edit of which nothing more is known', { action: 'updated', expenseId: 23, changes: null }, { text: 'Riya edited "Dinner"', note: undefined }],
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
    ['a new currency of a group', { action: 'updated', logType: 'ChangeCurrency', expenseName: 'the currency from GBP to EUR', currency: 'EUR' },
      { kind: 'other', text: 'Riya changed the currency from GBP to EUR', groupName: 'Goa trip', icon: 'pencil', currency: 'EUR', expenseId: undefined }],
    ['renaming a group', { action: 'renamed', logType: 'RenameGroup', expenseName: '"Goa" to "Goa trip"' }, { kind: 'other', text: 'Riya renamed "Goa" to "Goa trip"', groupName: 'Goa trip', icon: 'pencil', expenseId: undefined }],
    ['a deleted group that you can restore', { actor: 'You', action: 'deleted', logType: 'DeleteGroup', expenseName: 'Goa trip', groupId: null, deletedGroupId: 1, restoreUntil: '2027-01-22T08:00:00' },
      { kind: 'other', text: 'You deleted the group "Goa trip"', note: 'Can be restored until Fri 22 Jan 2027', restorable: { groupId: 1, name: 'Goa trip' }, groupName: '', icon: 'trash-2', expenseId: undefined, deletion: undefined }],
    ['a deleted group that only others can restore', { action: 'deleted', logType: 'DeleteGroup', expenseName: 'Goa trip', groupId: null, deletedGroupId: 1, restoreUntil: null },
      { text: 'Riya deleted the group "Goa trip"', note: undefined, restorable: undefined }],
    ['the deletion of a group that is back', { action: 'deleted', logType: 'DeleteGroup', expenseName: 'Goa trip' }, { text: 'Riya deleted the group "Goa trip"', note: undefined, restorable: undefined }],
    ['restoring a group', { action: 'restored', logType: 'RestoreGroup', expenseName: 'Goa trip' }, { kind: 'other', text: 'Riya restored the group "Goa trip"', groupName: '', icon: 'refresh-cw' }],
    ['an unknown action', { action: 'mergedgroup', expenseName: 'Goa 2027' }, { kind: 'other', text: 'Riya mergedgroup Goa 2027', groupName: 'Goa trip', expenseId: undefined }],
    ['an unknown action without a text', { action: 'archived', expenseName: '' }, { text: 'Riya archived' }]
  ] as [string, Partial<ActivityItem>, object][]) {
    it(name, () => Object.entries(expected).forEach(([key, value]) =>
      expect(row(item)[key as keyof ActivityRow]).withContext(key).toEqual(value)));
  }

  it('has the details of a payment, as far as the API sends them', () => {
    const payment = (more: Partial<ActivityItem>) => row({ actor: 'You', action: 'settleup', settlementId: 4, paidToName: 'Kabir', ...more }).payment;
    expect(payment({ recordedByName: 'Riya' }))
      .toEqual({ settlementId: 4, from: 'You', to: 'Kabir', recordedBy: 'Riya', day: 'Wed 23 Dec 2026' });
    expect(payment({ recordedByName: null })!.recordedBy).toBeUndefined();
    expect([payment({ settlementId: undefined }), payment({ paidToName: undefined })]).withContext('an older API').toEqual([undefined, undefined]);
  });

  it('says what a row opens', () => {
    expect(target(row({ expenseId: 23 }))).toBe('expense=23');
    expect(target(row({ action: 'settleup', settlementId: 4, paidToName: 'Kabir' }))).toBe('payment=4');
    expect(target(row({ action: 'left' }))).toBeUndefined();
    expect(targetSelector('payment=4')).toBe('[data-payment="4"]');
  });

  it('opens a deleted expense from its deletion, when the API has kept it', () => {
    expect(row({ action: 'deleted', expenseId: null, deletedExpenseId: 23 })).toEqual(jasmine.objectContaining({ expenseId: 23, deleted: true }));
    expect(row({ action: 'deleted', expenseId: null, deletedExpenseId: null })).toEqual(jasmine.objectContaining({ expenseId: undefined, deleted: false }));
    expect(row({ action: 'deleted', expenseId: 23, deletedExpenseId: null }).deleted).withContext('restored').toBeFalse();
    expect(row({ action: 'restored', expenseId: 23 })).toEqual(jasmine.objectContaining({ kind: 'expense', text: 'Riya restored "Dinner"', deleted: false }));
  });

  const none = { name: null, amount: null, category: null, payers: false, shares: false, added: [], addedCount: 0, removed: [], removedCount: 0 };
  for (const [changes, note] of [
    [{}, 'No changes'],
    [{ name: { from: 'Snacks', to: 'Dinner' } }, 'Name was "Snacks"'],
    [{ amount: { from: 900, to: 1000.5 }, shares: true }, '₹900.00 to ₹1,000.50'],
    [{ category: { from: 1, to: 2 } }, 'Food to Travel'],
    [{ category: { from: 77, to: 2 } }, 'Now Travel'],
    [{ shares: true }, 'Shares changed'],
    [{ expenseDate: { from: '2026-12-23', to: '2026-03-01' } }, 'Date is now Sun 1 Mar 2026'],
    [{ note: 'removed' }, 'Note removed'],
    [{ amount: { from: 1, to: 2 }, expenseDate: { from: null, to: '2025-12-31' }, note: 'added' }, '₹1.00 to ₹2.00. Date is now Wed 31 Dec 2025. Note added'],
    [{ payers: true }, 'Payers changed'],
    [{ amount: { from: 900, to: 1000 }, payers: true, shares: true }, '₹900.00 to ₹1,000.00'],
    [{ shares: true, removed: ['You'], removedCount: 1 }, 'Removed you'],
    [{ shares: true, added: ['Chen', 'Dev'], addedCount: 2, removed: ['You', 'Ben', 'Eve'], removedCount: 5 }, 'Added Chen and Dev. Removed you, Ben, Eve and 2 others'],
    [{ shares: true, added: ['A', 'B', 'C'], addedCount: 4 }, 'Added A, B, C and 1 other'],
    [{ amount: { from: 1, to: 2 }, payers: true, shares: true, added: ['Chen'], addedCount: 1, name: { from: '<b>x</b>', to: 'y' } }, 'Name was "<b>x</b>". ₹1.00 to ₹2.00. Added Chen']
  ] as [object, string][]) {
    it(`sums up an edit: ${note}`, () => expect(row({ action: 'updated', expenseId: 23, changes: { ...none, ...changes } }).note).toBe(note));
  }

  it('sums up an edit in the currency of the group', () =>
    expect(row({ action: 'updated', expenseId: 23, currency: 'USD', changes: { ...none, amount: { from: 20, to: 25.5 } } }).note).toBe('$20.00 to $25.50'));

  it('says the day, or that there is none', () => {
    expect(row({ createdAt: '2026-12-22T18:20:00' }).day).toBe('Yesterday');
    expect(row({ createdAt: '0001-01-01T00:00:00' }).day).toBe('No date');
  });
});

import { GroupExpense, GroupOverview, GroupPayment } from './group-overview';
import { groupRows } from './group-rows';

describe('groupRows', () => {
  const members = [[7, 'Ananya'], [8, 'Dev'], [9, 'Meera']].map(([memberId, memberName]) => ({ memberId, memberName })) as GroupOverview['members'];
  const expense = (more: Partial<GroupExpense>): GroupExpense =>
    ({ expenseId: 1, name: 'Dinner', amount: 3860, paidBy: 'Meera', createdAt: '2026-12-12T15:00:00', youOwe: 0, youLent: 0, ...more });
  const payment = (from: number, to: number, createdAt: string): GroupPayment => ({
    settlementId: from, paidByUserId: from, paidByName: members.find(m => m.memberId === from)!.memberName, paidToUserId: to,
    paidToName: members.find(m => m.memberId === to)!.memberName, amount: 1500, createdAt
  });
  const rows = (expenses: GroupExpense[], settlements: GroupPayment[] = [], people = members) =>
    groupRows({ expenses, settlements, members: people } as GroupOverview, 7);
  const row = (more: Partial<GroupExpense>, people = members) => rows([expense(more)], [], people)[0];

  it('says who paid, and how many others', () => {
    expect(row({}).groupName).toBe('Meera paid ₹3,860.00');
    expect(row({ payerCount: 3 }).groupName).toBe('Meera +2 paid ₹3,860.00');
    expect(row({ paidBy: 'Ananya', payerCount: 1 }).groupName).toBe('You paid ₹3,860.00');
  });

  it('can be searched by the name behind "You", and a payment by its amount', () => {
    expect(row({ paidBy: 'Ananya' }).search).toBe('dinner you paid ₹3860.00 ananya');
    const [paid] = rows([], [payment(8, 7, '2026-12-14T10:00:00')]);
    expect(paid.text).toBe('Dev paid you');
    expect(paid.search).toBe('dev paid you payment dev ananya ₹1500.00');
  });

  it('has the details of a payment, with who recorded it if that is known', () => {
    const details = (more: Partial<GroupPayment>) => rows([], [{ ...payment(8, 7, '2026-12-14T10:00:00'), ...more }])[0].payment!;
    expect(details({ recordedByUserId: 9, recordedByName: 'Meera' }))
      .toEqual(jasmine.objectContaining({ settlementId: 8, from: 'Dev', to: 'You', recordedBy: 'Meera', day: 'Mon 14 Dec 2026' }));
    expect(details({ recordedByUserId: 7, recordedByName: 'Ananya' }).recordedBy).toBe('You');
    expect([details({ recordedByUserId: null, recordedByName: null }).recordedBy, details({}).recordedBy]).toEqual([undefined, undefined]);
  });

  it('does not say "You" when two people have the same name', () => {
    expect(row({ paidBy: 'Ananya' }, [...members, { memberId: 10, memberName: 'Ananya', memberEmail: '' }]).groupName).toBe('Ananya paid ₹3,860.00');
  });

  for (const [name, more, label, amount, color = 'text-ink'] of [
    ['your share', { youOwe: 965, yourShare: 965 }, 'Your share', 965, 'text-owe'],
    ['the whole share when you paid a part of it', { youOwe: 65, yourShare: 965 }, 'Your share', 965, 'text-owe'],
    ['what you lent', { youLent: 9300, yourShare: 3100 }, 'You lent', 9300, 'text-get'],
    ['nothing when you are not part of it', { yourShare: 0 }, undefined, undefined],
    ['what you borrowed with an older API', { youOwe: 65 }, 'You borrowed', 65, 'text-owe'],
    ['nothing with an older API when nothing is open', {}, undefined, undefined]
  ] as const) {
    it(`shows ${name}`, () => expect([row(more).label, row(more).amount as number | undefined, row(more).color]).toEqual([label, amount, color]));
  }

  it('puts payments between the expenses, the newest first', () => {
    const list = rows([expense({ createdAt: '2026-12-13T10:00:00' }), expense({ expenseId: 2, createdAt: '2026-12-11T10:00:00.5' })],
      [payment(8, 7, '2026-12-14T10:00:00'), payment(7, 9, '2026-12-12T10:00:00.123'), payment(8, 9, '2026-12-11T10:00:00')]);
    expect(list.map(item => [item.text, item.expenseId])).toEqual([
      ['Dev paid you', undefined], ['Dinner', 1], ['You paid Meera', undefined], ['Dinner', 2], ['Dev paid Meera', undefined]]);
  });

  it('goes by the date of an expense, then by when it was entered', () => {
    const list = rows([
      expense({ name: 'entered last', createdAt: '2026-12-13T10:00:00', expenseDate: '2026-12-11' }),
      expense({ name: 'on the day', createdAt: '2026-12-11T10:00:00', expenseDate: '2026-12-11' }),
      expense({ name: 'long ago', createdAt: '2026-12-14T10:00:00', expenseDate: '2019-01-01' })
    ], [payment(8, 7, '2026-12-11T12:00:00'), payment(7, 9, '2026-12-11T18:30:00')]);
    expect(list.map(item => [item.day, item.text])).toEqual([
      ['2026-12-12', 'You paid Meera'], ['2026-12-11', 'entered last'], ['2026-12-11', 'Dev paid you'], ['2026-12-11', 'on the day'], ['2019-01-01', 'long ago']]);
  });

  it('has what is without a day or time last, in the order of the API', () => {
    const missing = { createdAt: null! };
    const sorted = [
      expense({ name: 'day and time', createdAt: '2026-03-01T08:00:00', expenseDate: '2026-03-06' }), expense({ name: 'day only', ...missing, expenseDate: '2026-03-06' }),
      expense({ name: 'time only', createdAt: '2026-03-02T08:00:00' }), expense({ name: 'nothing 2', ...missing }), expense({ name: 'nothing 1', ...missing })
    ];
    const names = (list: GroupExpense[]) => rows(list).map(item => item.text);
    expect(names(sorted)).toEqual(['day and time', 'day only', 'time only', 'nothing 2', 'nothing 1']);
    const [both, day, time, two, one] = sorted;
    expect(names([two, day, one, both, time])).toEqual(['day and time', 'day only', 'time only', 'nothing 2', 'nothing 1']);
    expect(rows([], [payment(8, 7, null!), payment(7, 9, '2026-03-01T08:00:00')]).map(item => item.text)).toEqual(['You paid Meera', 'Dev paid you']);
  });

  it('gives rows of one Indian day the same day', () => {
    const [a, b, c] = rows(['2026-12-12T18:30:00', '2026-12-12T18:29:00', '2026-12-11T18:30:00'].map(createdAt => expense({ createdAt })));
    expect([a.day, b.day, c.day]).toEqual(['2026-12-13', '2026-12-12', '2026-12-12']);
  });
});

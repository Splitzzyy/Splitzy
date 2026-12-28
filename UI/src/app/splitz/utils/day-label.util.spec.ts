import { dayLabel, expenseDay, plainDayLabel } from './day-label.util';

describe('dayLabel', () => {
  // Wednesday 23 December 2026, 14:00 in India
  const now = Date.parse('2026-12-23T08:30:00Z');

  for (const [time, label, why] of [
    ['2026-12-23T08:00:00', 'Today', 'without Z it is UTC'],
    ['2026-12-23T08:00:00Z', 'Today', 'with Z'],
    ['2026-12-23T13:30:00.1234567+05:30', 'Today', 'with an offset'],
    ['2026-12-22T18:40:00', 'Today', '00:10 in India, still the 22nd in UTC'],
    ['2026-12-22T18:20:00', 'Yesterday', '23:50 in India, 14 hours ago'],
    ['2026-12-21T18:30:00', 'Yesterday', '00:00 in India'],
    ['2026-12-21T18:29:59.999999', 'Mon 21 Dec', 'the end of the day before yesterday'],
    ['2026-09-05T06:00:00', 'Sat 5 Sep', 'three letters for every month'],
    ['2026-01-01T00:00:00', 'Thu 1 Jan', 'this year'],
    ['2025-12-31T18:30:00', 'Thu 1 Jan', 'New Year in India, 2025 in UTC'],
    ['2025-12-31T18:29:00', 'Wed 31 Dec 2025', 'last year'],
    ['0001-01-01T00:00:00', '', 'no time in the API'],
    [null, '', 'null'], [undefined, '', 'missing'], ['soon', '', 'not a time']
  ] as const) {
    it(`${time} is "${label}": ${why}`, () => expect(dayLabel(time, now)).toBe(label));
  }

  it('takes the day of an expense from its date, or from when it was entered in India', () => {
    expect(expenseDay({ expenseDate: '2026-03-01', createdAt: '2026-12-22T18:40:00' })).toBe('2026-03-01');
    expect(expenseDay({ createdAt: '2026-12-22T18:29:59' })).toBe('2026-12-22');
    expect(expenseDay({ expenseDate: null, createdAt: '2026-12-22T18:30:00' })).toBe('2026-12-23');
    for (const createdAt of [null, undefined, '0001-01-01T00:00:00']) expect(expenseDay({ createdAt })).toBe('');
  });

  it('never moves a plain day', () => {
    expect(['2026-12-23', '2026-12-22', '2026-12-21', '2026-01-01', '2025-12-31', ''].map(day => plainDayLabel(day, now)))
      .toEqual(['Today', 'Yesterday', 'Mon 21 Dec', 'Thu 1 Jan', 'Wed 31 Dec 2025', '']);
  });

  it('finds yesterday across the turn of the year', () => {
    const newYear = Date.parse('2026-12-31T18:40:00Z'); // 1 January 2027, 00:10 in India
    expect(dayLabel('2026-12-31T18:35:00', newYear)).toBe('Today');
    expect(dayLabel('2026-12-31T18:20:00', newYear)).toBe('Yesterday');
    expect(dayLabel('2026-12-30T18:20:00', newYear)).toBe('Wed 30 Dec 2026');
  });
});

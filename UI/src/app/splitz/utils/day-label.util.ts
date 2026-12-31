const DAY = 24 * 60 * 60 * 1000;
const format = new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Kolkata', weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' });

function dayIn(time: number): { day: string; year: string } {
  const parts = Object.fromEntries(format.formatToParts(time).map(({ type, value }) => [type, value]));
  return { day: `${parts['weekday']} ${parts['day']} ${parts['month']}`, year: parts['year'] };
}

/** Server times are UTC, most of them without a Z. NaN for a missing time. */
export const serverTime = (time: string | null | undefined) =>
  Date.parse(/(Z|[+-]\d\d:\d\d)$/.test(time ?? '') ? time! : time + 'Z');

// The API has the same 5:30 in Expense.DayOf and GetGroupOverview
const AHEAD = 5.5 * 60 * 60 * 1000;

/** The date in India, to be read with getUTC...() and toISOString(). Cheap: Intl takes a second for 400 expenses on a slow phone. */
export const inIndia = (time: number) => new Date(time + AHEAD);

/** The day of a time in India, like "2026-12-12". Empty for a missing time. */
export const dayInIndia = (time: number) => time > 0 ? inIndia(time).toISOString().slice(0, 10) : '';

/** The day an expense counts for (#286), like "2026-12-12". An older API sends only when it was entered. */
export const expenseDay = ({ expenseDate, createdAt }: { expenseDate?: string | null; createdAt?: string | null }) =>
  expenseDate ?? dayInIndia(serverTime(createdAt));

/** dayLabel of a day like "2026-12-12": noon in UTC is the same day in India. */
export const plainDayLabel = (day: string, now?: number) => dayLabel(`${day}T12:00`, now);

/** "Thu 31 Dec 2026", with the year and never "Today". Nothing for a missing time. */
export const fullDay = (value: string | null | undefined) => dayLabel(value, 0);

/**
 * "Today", "Yesterday", "Sat 12 Dec", or "Sat 13 Dec 2025" when it isn't this year: calendar days in India, wherever
 * the browser is. Nothing for a missing time.
 */
export function dayLabel(value: string | null | undefined, now = Date.now()): string {
  const time = serverTime(value);
  if (!(time > 0)) return ''; // also the year 1, which the API sends when it has no time
  const { day, year } = dayIn(time);
  const isDay = (other: number) => dayIn(other).day === day && dayIn(other).year === year;
  if (isDay(now)) return 'Today';
  if (isDay(now - DAY)) return 'Yesterday';
  return year === dayIn(now).year ? day : `${day} ${year}`;
}

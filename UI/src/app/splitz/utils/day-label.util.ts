const DAY = 24 * 60 * 60 * 1000;
const format = new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Kolkata', weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' });

function dayIn(time: number): { day: string; year: string } {
  const parts = Object.fromEntries(format.formatToParts(time).map(({ type, value }) => [type, value]));
  return { day: `${parts['weekday']} ${parts['day']} ${parts['month']}`, year: parts['year'] };
}

/** Server times are UTC, most of them without a Z. NaN for a missing time. */
export const serverTime = (time: string | null | undefined) =>
  Date.parse(/(Z|[+-]\d\d:\d\d)$/.test(time ?? '') ? time! : time + 'Z');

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

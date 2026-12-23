/** The date at a place, which may differ from the date of the reader. */
export function today(timeZone?: string, now = new Date()): string {
  // The Swedish format is the one of ISO 8601.
  return new Intl.DateTimeFormat('sv-SE', { dateStyle: 'short', timeZone }).format(now);
}

export function addDays(date: string, days: number): string {
  const day = new Date(`${date}T00:00:00Z`);
  day.setUTCDate(day.getUTCDate() + days);
  return day.toISOString().slice(0, 10);
}

/** The platform answers for so many days at once. */
export const MAX_DAYS = 62;

export type PeriodProblem = 'missing' | 'order' | 'past' | 'long';

export function periodProblem(from: string | null, until: string | null, now: string): PeriodProblem | null {
  if (!from || !until) return 'missing';
  if (until < from) return 'order';
  if (until < now) return 'past';
  return addDays(from, MAX_DAYS - 1) < until ? 'long' : null;
}

/** The months that a period touches, from 1 to 12. */
export function monthsOf(from: string, until: string): number[] {
  const months: number[] = [];
  for (let day = `${from.slice(0, 7)}-01`; day <= until; day = `${addDays(day, 31).slice(0, 7)}-01`) months.push(Number(day.slice(5, 7)));
  return months;
}

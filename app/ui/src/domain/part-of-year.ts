/** The same days in every year, written as the API does, such as 12-24. They can go over the turn of the year. */
export interface PartOfYear {
  from: string;
  until: string;
}

/** The platform answers for so many days at once. */
export const MAX_DAYS = 92;

const two = (number: number) => String(number).padStart(2, '0');
export const write = (month: number, day: number): string => `${two(month)}-${two(day)}`;
export const read = (part: string): { month: number; day: number } => ({ month: Number(part.slice(0, 2)), day: Number(part.slice(3)) });

/** Of a month in a leap year, so that 29 February can be chosen. */
export const lengthOf = (month: number): number => new Date(Date.UTC(2024, month, 0)).getUTCDate();

export const isPart = (value: unknown): value is string => {
  if (typeof value !== 'string' || !/^\d\d-\d\d$/.test(value)) return false;
  const { month, day } = read(value);
  return month >= 1 && month <= 12 && day >= 1 && day <= lengthOf(month);
};

export const wholeMonth = (month: number): PartOfYear => ({ from: write(month, 1), until: write(month, lengthOf(month)) });

/** The month that these days are, from 1 to 12, or null when they are something else. */
export function monthOf({ from, until }: PartOfYear): number | null {
  const { month } = read(from);
  const whole = wholeMonth(month);
  return whole.from === from && whole.until === until ? month : null;
}

/** How many days there are at most. */
export function countDays({ from, until }: PartOfYear): number {
  const at = (year: number, part: string) => Date.parse(`${year}-${part}T00:00:00Z`) / 86_400_000;
  // Over the turn of the year 29 February counts in the second one.
  return until < from ? at(2024, until) - at(2023, from === '02-29' ? '03-01' : from) + 1 : at(2024, until) - at(2024, from) + 1;
}

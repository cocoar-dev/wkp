import { expect, test } from 'vitest';
import { countDays, isPart, monthOf, wholeMonth } from './part-of-year';

test('a month has all its days, also in a leap year', () => {
  expect(wholeMonth(2)).toEqual({ from: '02-01', until: '02-29' });
  expect(monthOf({ from: '02-01', until: '02-29' })).toBe(2);
  expect(monthOf({ from: '02-01', until: '02-28' })).toBeNull();
  expect(monthOf({ from: '02-01', until: '03-31' })).toBeNull();
});

test('only a day that exists in some year is one', () => {
  for (const day of ['02-29', '12-31', '01-01']) expect(isPart(day)).toBe(true);
  for (const day of ['02-30', '13-01', '00-10', '2-1', '04-31', null, ['01-01']]) expect(isPart(day)).toBe(false);
});

test('the days are counted over the turn of the year', () => {
  expect(countDays({ from: '12-24', until: '12-26' })).toBe(3);
  expect(countDays({ from: '12-28', until: '01-06' })).toBe(10);
  expect(countDays({ from: '06-01', until: '08-31' })).toBe(92);
  expect(countDays({ from: '12-01', until: '02-29' })).toBe(91);
  expect(countDays({ from: '05-05', until: '05-05' })).toBe(1);
});

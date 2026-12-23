import { expect, test } from 'vitest';
import { monthsOf, periodProblem, today } from './days';

test('the date depends on the place', () => {
  const now = new Date('2026-12-23T23:30:00Z');
  expect(today('Europe/Vienna', now)).toBe('2026-12-24');
  expect(today('America/New_York', now)).toBe('2026-12-23');
});

test('a period of at most 62 days that is not over', () => {
  const now = '2026-12-23';
  expect(periodProblem('2026-12-23', '2026-12-23', now)).toBeNull();
  expect(periodProblem('2026-12-01', '2026-12-24', now)).toBeNull();
  expect(periodProblem(null, '2026-12-24', now)).toBe('missing');
  expect(periodProblem('2026-12-25', '2026-12-24', now)).toBe('order');
  expect(periodProblem('2026-12-20', '2026-12-22', now)).toBe('past');
  expect(periodProblem('2027-01-01', '2027-03-03', now)).toBeNull();
  expect(periodProblem('2027-01-01', '2027-03-04', now)).toBe('long');
});

test('a period touches months over the end of the year', () => {
  expect(monthsOf('2026-12-31', '2027-02-01')).toEqual([12, 1, 2]);
  expect(monthsOf('2027-01-31', '2027-01-31')).toEqual([1]);
});

import { expect, test } from 'vitest';
import { DAILY, MONTHLY, toShown, toStored } from './values';

test('shares are read in percent, and gusts in kilometres per hour', () => {
  expect(toShown(MONTHLY.rainDayShare, 0.29)).toBe(29);
  expect(toShown(DAILY.gustMax, 15.4)).toBe(55);
  expect(toStored(MONTHLY.rainDayShare, 29)).toBe(0.29);
});

test('what somebody enters is read the same again', () => {
  for (let value = 0; value <= 432; value++) expect(toShown(DAILY.gustMax, toStored(DAILY.gustMax, value))).toBe(value);
  for (let value = 0; value <= 100; value++) expect(toShown(DAILY.rainProbability, toStored(DAILY.rainProbability, value))).toBe(value);
});

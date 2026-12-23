import { expect, test } from 'vitest';
import type { Origin } from '../api/contracts';
import { groupOrigins, yearsOf } from './origins';

const origin = (change: Partial<Origin> = {}): Origin => ({
  kind: 'measured', source: 'a', station: 'Oak Hill', stationId: '1', lat: 1, lon: 2, distanceKm: 3, fromYear: 2016, untilYear: 2025, years: 10, recent: true, ...change,
});

test('values of the same station and years are one line', () => {
  const groups = groupOrigins({ temperatureMax: origin(), temperatureMin: origin(), rainAmount: origin({ years: 9 }), sunshineHours: origin({ source: 'b' }) });
  expect(groups.map((g) => g.fields)).toEqual([['temperatureMax', 'temperatureMin'], ['rainAmount'], ['sunshineHours']]);
});

test('the years span all values', () => {
  expect(yearsOf({ temperatureMax: origin(), rainAmount: origin({ fromYear: 1991, untilYear: 2020 }) })).toEqual({ from: 1991, until: 2025 });
  expect(yearsOf({})).toBeNull();
});

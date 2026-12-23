import { expect, test } from 'vitest';
import { type SearchState, askedFields, crossed, fromQuery, noLimits, toQuery, toQuestion } from './search';

const search = (change: Partial<SearchState> = {}): SearchState => ({
  month: 9,
  around: { lat: 48.2, lon: 16.4, elevation: 170, name: 'Oak Hill' },
  radiusKm: 800,
  limits: { ...noLimits(), temperatureMax: { from: 25, to: null }, rainDayShare: { from: null, to: 29 } },
  order: 'near',
  ...change,
});

test('a search survives the address of the page', () => {
  expect(fromQuery(toQuery(search()), 1)).toEqual(search());
  const world = search({ around: null, radiusKm: 1500, order: 'dry' });
  expect(fromQuery(toQuery(world), 1)).toEqual(world);
});

test('nonsense in the address falls back', () => {
  expect(fromQuery({ month: '13', radiusKm: '-1', order: 'x', minTemperatureMax: 'abc' }, 4)).toEqual({ month: 4, around: null, radiusKm: 1500, limits: noLimits(), order: 'warm' });
});

test('the question has the units of the API', () => {
  expect(toQuestion(search(), 'de')).toEqual({
    month: 9, lat: 48.2, lon: 16.4, radiusKm: 800, minTemperatureMax: '25', maxRainDayShare: '0.29', sort: 'distance', limit: 50, positions: true, lang: 'de',
  });
  expect(toQuestion(search({ around: null }), 'en')).toMatchObject({ sort: '-temperatureMax' });
});

test('knows what is asked and what cannot be', () => {
  expect(askedFields(search().limits)).toEqual(['temperatureMax', 'rainDayShare']);
  expect(crossed(search().limits)).toBeUndefined();
  expect(crossed({ ...noLimits(), rainAmount: { from: 5, to: 4 } })).toBe('rainAmount');
});

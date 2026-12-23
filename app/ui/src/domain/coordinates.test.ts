import { expect, test } from 'vitest';
import { placeFromQuery, placeToQuery, readCoordinates } from './coordinates';

test.each([
  ['48.21, 16.37', 48.21, 16.37, null],
  ['48.21,16.37', 48.21, 16.37, null],
  ['48,21 16,37', 48.21, 16.37, null],
  ['48,21, 16,37, 170 m', 48.21, 16.37, 170],
  ['48.21° N, 16.37° O', 48.21, 16.37, null],
  ['33.9 S 18.4 E 25', -33.9, 18.4, 25],
  ['16.37 E, 48.21 N', 48.21, 16.37, null],
  ['-33.9; −70.6', -33.9, -70.6, null],
])('reads %s', (text, lat, lon, elevation) => expect(readCoordinates(text)).toEqual({ lat, lon, elevation }));

test.each(['Oak Hill', '48,21', 'Route 66 12', '91, 10', '10, 181', '1 2 3 4', 'Hill 10 20'])('%s is a name', (text) => expect(readCoordinates(text)).toBeNull());

test('a place survives the address of the page', () => {
  const place = { lat: -33.9, lon: 18.4, elevation: 0, name: 'Oak Hill' };
  expect(placeFromQuery(placeToQuery(place))).toEqual(place);
  expect(placeFromQuery(placeToQuery({ ...place, elevation: null, name: null }))).toEqual({ ...place, elevation: null, name: null });
  expect(placeFromQuery({ lat: '', lon: '10' })).toBeNull();
});

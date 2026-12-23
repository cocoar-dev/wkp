import { expect, test } from 'vitest';
import { circle, kilometres } from './circle';

test('every point of a circle is as far from its middle', () => {
  const middle = { lat: 48, lon: 16 };
  for (const [lon, lat] of circle(middle, 50)!) expect(kilometres(middle, { lat, lon })).toBeCloseTo(50, 0);
});

test('a circle closes', () => {
  const line = circle({ lat: 48, lon: 16 }, 1500)!;
  expect(line.at(-1)![0]).toBeCloseTo(line[0]![0], 6);
  expect(line.at(-1)![1]).toBeCloseTo(line[0]![1], 6);
});

test('there is no circle around a pole', () => expect(circle({ lat: 70, lon: 10 }, 3000)).toBeNull());

import { expect, test } from 'vitest';
import { initials, readable } from './names';

test('names in capitals become readable, others stay', () => {
  expect(readable('OAK HILL/WEST')).toBe('Oak Hill/West');
  expect(readable('ÖDEN')).toBe('Öden');
  expect(readable('McDowell Field')).toBe('McDowell Field');
  expect(readable('A1')).toBe('A1');
});

test('initials take two parts', () => expect(initials('mira.hofer@example.org')).toBe('MH'));

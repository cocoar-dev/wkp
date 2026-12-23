import type { Position } from '../api/contracts';

/** What to look at. Without an elevation nobody can check whether a station is at a similar height. */
export interface LookedAt extends Position {
  name: string | null;
  elevation: number | null;
}

const NUMBER = /([-−+]?\d+(?:[.,]\d+)?)\s*°?\s*(?:([NSEWO])(?![\p{L}]))?/giu;

/** Reads coordinates as people write or copy them, with an elevation behind them if they know it. */
export function readCoordinates(text: string): (Position & { elevation: number | null }) | null {
  const parts = [...text.matchAll(NUMBER)];
  if (parts.length < 2 || parts.length > 3 || !/^[\s,;/m]*$/i.test(text.replace(NUMBER, ''))) return null;
  const numbers = parts.map(([, number, side]) => ({
    value: Number(number!.replace('−', '-').replace(',', '.')) * (/[SW]/i.test(side ?? '') ? -1 : 1),
    side: side?.toUpperCase(),
  }));
  const [first, second, height] = numbers as [(typeof numbers)[0], (typeof numbers)[0], (typeof numbers)[0]?];
  const swapped = /[EWO]/.test(first.side ?? '') || /[NS]/.test(second.side ?? '');
  const [lat, lon] = swapped ? [second.value, first.value] : [first.value, second.value];
  if (Math.abs(lat) > 90 || Math.abs(lon) > 180 || height?.side) return null;
  return { lat, lon, elevation: height?.value ?? null };
}

type Query = Record<string, unknown>;
const numberOf = (value: unknown): number | null => (typeof value === 'string' && value.trim() !== '' && Number.isFinite(Number(value)) ? Number(value) : null);

export function placeFromQuery(query: Query): LookedAt | null {
  const [lat, lon] = [numberOf(query.lat), numberOf(query.lon)];
  if (lat === null || lon === null || Math.abs(lat) > 90 || Math.abs(lon) > 180) return null;
  return { lat, lon, elevation: numberOf(query.elevation), name: typeof query.name === 'string' && query.name ? query.name : null };
}

export const placeToQuery = ({ lat, lon, elevation, name }: LookedAt): Record<string, string> => ({
  lat: String(lat),
  lon: String(lon),
  ...(elevation === null ? {} : { elevation: String(elevation) }),
  ...(name ? { name } : {}),
});

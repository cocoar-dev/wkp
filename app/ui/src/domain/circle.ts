import type { Position } from '../api/contracts';

const EARTH_KM = 6371;
const rad = Math.PI / 180;

/** Longitude and latitude around a position. Null when a pole is inside: a flat map has no line for that. */
export function circle({ lat, lon }: Position, radiusKm: number): [number, number][] | null {
  const angle = radiusKm / EARTH_KM;
  if (Math.abs(lat) + angle / rad >= 85) return null;
  return Array.from({ length: 97 }, (_, i) => {
    const bearing = (i / 48) * Math.PI;
    const y = Math.asin(Math.sin(lat * rad) * Math.cos(angle) + Math.cos(lat * rad) * Math.sin(angle) * Math.cos(bearing));
    const x = Math.atan2(Math.sin(bearing) * Math.sin(angle) * Math.cos(lat * rad), Math.cos(angle) - Math.sin(lat * rad) * Math.sin(y));
    return [lon + x / rad, y / rad];
  });
}

/** Near enough for what is close together. */
export const kilometres = (a: Position, b: Position): number =>
  Math.hypot((b.lon - a.lon) * Math.cos(((a.lat + b.lat) / 2) * rad), b.lat - a.lat) * EARTH_KM * rad;

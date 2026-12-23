import type { Field, ForecastOrigin, Origin } from '../api/contracts';

export type AnyOrigin = Origin | ForecastOrigin;

export const isMeasured = (origin: AnyOrigin): origin is Origin => origin.kind === 'measured';
export const pointOf = (origin: AnyOrigin): string => (isMeasured(origin) ? origin.stationId : origin.pointId);

export interface OriginGroup {
  fields: Field[];
  origin: AnyOrigin;
}

/** Values that share an origin are one line. */
export function groupOrigins(origins: Partial<Record<Field, AnyOrigin>>): OriginGroup[] {
  const groups = new Map<string, OriginGroup>();
  for (const [field, origin] of Object.entries(origins) as [Field, AnyOrigin][]) {
    const state = isMeasured(origin) ? [origin.fromYear, origin.untilYear, origin.years] : [origin.issuedAt, origin.elevationAdjusted];
    const key = [origin.source, pointOf(origin), ...state].join('|');
    const group = groups.get(key);
    if (group) group.fields.push(field);
    else groups.set(key, { fields: [field], origin });
  }
  return [...groups.values()];
}

/** The first and the last year of all the values. */
export function yearsOf(origins: Partial<Record<Field, Origin>>): { from: number; until: number } | null {
  const all = Object.values(origins);
  return all.length ? { from: Math.min(...all.map((o) => o.fromYear)), until: Math.max(...all.map((o) => o.untilYear)) } : null;
}

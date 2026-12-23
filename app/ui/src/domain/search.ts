import type { Query } from '../api/client';
import type { MonthField } from '../api/contracts';
import { type LookedAt, placeFromQuery, placeToQuery } from './coordinates';
import { MONTHLY, MONTH_FIELDS, toShown, toStored } from './values';

export type Order = 'near' | 'warm' | 'dry';
export interface Limit {
  from: number | null;
  to: number | null;
}

/** What somebody looks for. The limits are as people read them. */
export interface SearchState {
  month: number;
  around: LookedAt | null;
  radiusKm: number;
  limits: Record<MonthField, Limit>;
  order: Order;
}

export const MAX_RADIUS = 20_000;
const DEFAULT_RADIUS = 1500;
const ORDERS: Record<Order, string> = { near: 'distance', warm: '-temperatureMax', dry: 'rainDayShare' };

export const noLimits = (): Record<MonthField, Limit> => Object.fromEntries(MONTH_FIELDS.map((field) => [field, { from: null, to: null }])) as Record<MonthField, Limit>;
export const askedFields = (limits: Record<MonthField, Limit>): MonthField[] => MONTH_FIELDS.filter((field) => limits[field].from !== null || limits[field].to !== null);

const capital = (field: string) => field.charAt(0).toUpperCase() + field.slice(1);

/** The limits have the names and units of the API, in the address of the page too. */
function limitsToQuery(limits: Record<MonthField, Limit>): Record<string, string> {
  const query: Record<string, string> = {};
  for (const field of MONTH_FIELDS) {
    const { from, to } = limits[field];
    if (from !== null) query[`min${capital(field)}`] = String(toStored(MONTHLY[field], from));
    if (to !== null) query[`max${capital(field)}`] = String(toStored(MONTHLY[field], to));
  }
  return query;
}

export const toQuery = (search: SearchState): Record<string, string> => ({
  month: String(search.month),
  ...(search.around ? { ...placeToQuery(search.around), radiusKm: String(search.radiusKm) } : {}),
  ...limitsToQuery(search.limits),
  order: search.order,
});

export function fromQuery(query: Record<string, unknown>, thisMonth: number): SearchState {
  const number = (name: string): number | null => (typeof query[name] === 'string' && query[name] !== '' && Number.isFinite(Number(query[name])) ? Number(query[name]) : null);
  const month = number('month');
  const radius = number('radiusKm');
  const around = placeFromQuery(query);
  const order = Object.keys(ORDERS).find((key) => key === query.order) as Order | undefined;
  const limits = noLimits();
  for (const field of MONTH_FIELDS) {
    const [from, to] = [number(`min${capital(field)}`), number(`max${capital(field)}`)];
    limits[field] = { from: from === null ? null : toShown(MONTHLY[field], from), to: to === null ? null : toShown(MONTHLY[field], to) };
  }
  return {
    month: month && Number.isInteger(month) && month >= 1 && month <= 12 ? month : thisMonth,
    around,
    radiusKm: radius && radius > 0 && radius <= MAX_RADIUS ? radius : DEFAULT_RADIUS,
    limits,
    order: order && (around || order !== 'near') ? order : around ? 'near' : 'warm',
  };
}

export const RESULTS = 50;

export function toQuestion({ month, around, radiusKm, limits, order }: SearchState, lang: string): Query {
  return {
    month,
    ...(around ? { lat: around.lat, lon: around.lon, radiusKm } : {}),
    ...limitsToQuery(limits),
    sort: ORDERS[around || order !== 'near' ? order : 'warm'],
    limit: RESULTS,
    positions: true,
    lang,
  };
}

/** Limits that exclude everything are a slip, and the platform refuses them. */
export const crossed = (limits: Record<MonthField, Limit>): MonthField | undefined =>
  MONTH_FIELDS.find((field) => limits[field].from !== null && limits[field].to !== null && limits[field].from! > limits[field].to!);

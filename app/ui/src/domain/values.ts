import type { DayField, Field, MonthField } from '../api/contracts';

/** A kind of value as people read and write it. */
export interface Kind {
  unit: '°C' | '%' | 'mm' | 'h' | 'km/h';
  digits: number;
  /** What the API has times this is what people read. */
  factor: number;
  /** The limits of the API, as people read them. */
  min: number;
  max: number;
  /** Further away than this from what the source says is worth a second look. */
  far: number;
}

export const MONTHLY: Record<MonthField, Kind> = {
  temperatureMax: { unit: '°C', digits: 1, factor: 1, min: -90, max: 60, far: 3 },
  temperatureMin: { unit: '°C', digits: 1, factor: 1, min: -95, max: 50, far: 3 },
  rainDayShare: { unit: '%', digits: 0, factor: 100, min: 0, max: 100, far: 15 },
  rainAmount: { unit: 'mm', digits: 0, factor: 1, min: 0, max: 5000, far: 50 },
  sunshineHours: { unit: 'h', digits: 1, factor: 1, min: 0, max: 24, far: 2 },
};

export const DAILY: Record<Exclude<DayField, 'condition'>, Kind> = {
  temperatureMax: MONTHLY.temperatureMax,
  temperatureMin: MONTHLY.temperatureMin,
  rainProbability: { unit: '%', digits: 0, factor: 100, min: 0, max: 100, far: 40 },
  rainAmount: { unit: 'mm', digits: 1, factor: 1, min: 0, max: 2000, far: 20 },
  // The API has metres per second.
  gustMax: { unit: 'km/h', digits: 0, factor: 3.6, min: 0, max: 432, far: 40 },
};

export const MONTH_FIELDS = Object.keys(MONTHLY) as MonthField[];
export const DAY_FIELDS: DayField[] = ['temperatureMax', 'temperatureMin', 'condition', 'rainProbability', 'rainAmount', 'gustMax'];

/** Null for the kind of weather, which is a word. */
export const kindOf = (field: Field, ofDay: boolean): Kind | null => ((ofDay ? DAILY : MONTHLY) as Partial<Record<Field, Kind>>)[field] ?? null;

const rounded = (value: number, digits: number) => Number(value.toFixed(digits));

/** The value as people read it. */
export const toShown = (kind: Kind, value: number): number => rounded(value * kind.factor, kind.digits);

/** The value as the API takes it, exact enough to be read the same again. */
export const toStored = (kind: Kind, value: number): number => rounded(value / kind.factor, 5);

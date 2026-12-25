import type * as C from '../src/api/contracts';
import { addDays, today } from '../src/domain/days';

// Everything here is made up: the places, their weather and the people.

/** The time, or the one that the pictures of the documentation are taken at. */
export const clock = () => (process.env.MOCK_NOW ? new Date(process.env.MOCK_NOW) : new Date());
export const now = clock();
export const TODAY = today('Europe/Vienna', now);
export const LAST_YEAR = now.getFullYear() - 1;
const hoursAgo = (hours: number) => new Date(now.getTime() - hours * 3_600_000).toISOString();
const daysAgo = (days: number) => hoursAgo(days * 24);

export const sources: C.SourceInfo[] = [
  { key: 'dwd-climat', name: 'DWD CLIMAT', kind: 'typical', license: 'CC-BY-4.0', licenseUrl: 'https://creativecommons.org/licenses/by/4.0/', attribution: 'Data basis: Deutscher Wetterdienst', modification: 'Monthly values averaged over several years' },
  { key: 'dwd-mosmix', name: 'DWD MOSMIX', kind: 'forecast', license: 'CC-BY-4.0', licenseUrl: 'https://creativecommons.org/licenses/by/4.0/', attribution: 'Data basis: Deutscher Wetterdienst', modification: 'Hourly values combined into days' },
  { key: 'ecmwf-open-data', name: 'ECMWF Open Data', kind: 'forecast', license: 'CC-BY-4.0', licenseUrl: 'https://creativecommons.org/licenses/by/4.0/', attribution: 'Source: www.ecmwf.int', modification: 'Values of several hours combined into days' },
  { key: 'ghcn-daily', name: 'GHCN-Daily', kind: 'typical', license: 'CC0-1.0', licenseUrl: 'https://registry.opendata.aws/noaa-ghcn/', attribution: 'NOAA, Global Historical Climatology Network daily', modification: 'Daily values averaged over several years' },
  { key: 'ghcn-days', name: 'GHCN-Daily, single days', kind: 'history', license: 'CC0-1.0', licenseUrl: 'https://registry.opendata.aws/noaa-ghcn/', attribution: 'NOAA, Global Historical Climatology Network daily', modification: 'Values with a failed quality check left out' },
];

export interface Station extends C.Position {
  id: string;
  source: 'dwd-climat' | 'ghcn-daily';
  name: string;
  elevation: number;
  years: Omit<C.ReferenceYears, 'recent'>;
}

const recent = { fromYear: LAST_YEAR - 9, untilYear: LAST_YEAR, years: 10 };
const first: Station[] = [
  { id: 'S-EICH', source: 'ghcn-daily', name: 'EICHBERG', lat: 47.52, lon: 13.45, elevation: 520, years: { ...recent, years: 9 } },
  { id: '90001', source: 'dwd-climat', name: 'Eichberg Flugplatz', lat: 47.44, lon: 13.33, elevation: 470, years: recent },
  { id: '90002', source: 'dwd-climat', name: 'Hoher Stein', lat: 47.12, lon: 12.02, elevation: 2410, years: recent },
];
const beginnings = ['Ahorn', 'Birken', 'Buchen', 'Dorn', 'Erlen', 'Falken', 'Ginster', 'Hasel', 'Linden', 'Mohn', 'Raben', 'Weiden'];
const endings = ['au', 'bach', 'feld', 'hofen', 'tal', 'wald'];
/** A sequence that looks like chance and is always the same. */
const chance = (seed: number) => (Math.sin(seed * 127.1) * 43758.5453) % 1;
const rest: Station[] = Array.from({ length: 72 }, (_, i) => ({
  id: i % 3 ? `S-${i}` : String(90100 + i),
  source: i % 3 ? 'ghcn-daily' : 'dwd-climat',
  name: `${beginnings[i % 12]}${endings[Math.floor(i / 12)]}`,
  lat: Math.round((44.8 + Math.abs(chance(i + 1)) * 9) * 100) / 100,
  lon: Math.round((8 + Math.abs(chance(i + 90)) * 15) * 100) / 100,
  elevation: Math.round(80 + Math.abs(chance(i + 200)) * 700),
  years: i % 17 === 5 ? { fromYear: 1991, untilYear: 2020, years: 28 } : recent,
}));
export const stations: Station[] = [...first, ...rest];

const round = (value: number, digits: number) => Number(value.toFixed(digits));

/** What a station measures in a month. Only some of them measure sunshine, and few no rain. */
export function measured(station: Station, field: C.MonthField, month: number): number | undefined {
  const index = stations.indexOf(station);
  const season = Math.sin(((month - 4.2) / 12) * 2 * Math.PI);
  const max = 13 + (50 - station.lat) * 0.9 + 11.5 * season - (station.elevation - 300) * 0.006;
  const share = 0.29 + 0.07 * Math.sin(index) + 0.05 * Math.cos(month + index);
  switch (field) {
    case 'temperatureMax': return round(max, 1);
    case 'temperatureMin': return round(max - 8.5 - 2 * season, 1);
    case 'rainDayShare': return index % 11 === 7 ? undefined : round(share, 2);
    case 'rainAmount': return index % 11 === 7 ? undefined : Math.round(share * 230);
    case 'sunshineHours': return station.source === 'dwd-climat' ? round(5.4 + 3.3 * season, 1) : undefined;
  }
}

export const forecastPlaces = [
  { id: '11E', name: 'EICHBERG', lat: 47.5, lon: 13.42, elevation: 505 },
  { id: '12L', name: 'LINDENAU', lat: 49.1, lon: 15.2, elevation: 260 },
];

export type Lang = 'en' | 'de';
const steps = {
  temperature: [[0, 'freezing', 'frostig'], [8, 'cold', 'kalt'], [15, 'cool', 'kühl'], [22, 'mild', 'mild'], [28, 'warm', 'warm'], [34, 'hot', 'heiß'], [Infinity, 'very hot', 'sehr heiß']],
  rain: [[0.1, 'hardly any rain', 'kaum Regen'], [0.25, 'rarely rain', 'selten Regen'], [0.4, 'occasional rain', 'gelegentlich Regen'], [0.6, 'frequent rain', 'häufig Regen'], [Infinity, 'rain on most days', 'an den meisten Tagen Regen']],
} satisfies Record<string, [below: number, en: string, de: string][]>;
/** The values as a short sentence. */
export function sentence(values: { temperatureMax?: number; rainDayShare?: number }, lang: Lang): string | undefined {
  const word = (all: [number, string, string][], value: number | undefined) => (value === undefined ? [] : [all.find(([below]) => value < below)![lang === 'de' ? 2 : 1]]);
  const text = [...word(steps.temperature, values.temperatureMax), ...word(steps.rain, values.rainDayShare)].join(', ');
  return text ? `${text.charAt(0).toUpperCase()}${text.slice(1)}.` : undefined;
}

/** The last day that a station told of. */
export const MEASURED_UNTIL = addDays(TODAY, -7);
/** What a station measured on a day. Eichberg lacks days with rain in one year, and tells of snow only while it lies. */
export function onDay(station: Station, date: string): Partial<Record<C.HistoryField, number>> {
  if (date > MEASURED_UNTIL) return {};
  const [year, month, day] = date.split('-').map(Number) as [number, number, number];
  const at = month + (day - 15) / 30;
  const seed = year * 372 + month * 31 + day;
  const mild = 2.6 * chance(year * 12 + month) + 1.8 * chance(Math.floor(seed / 4)) + 2.4 * chance(seed);
  const wet = Math.abs(chance(seed + 7));
  const depth = Math.round(26 * Math.cos(((at - 1.3) / 12) * 2 * Math.PI) - 14 + 14 * chance(year));
  return {
    temperatureMax: round(measured(station, 'temperatureMax', at)! + mild, 1),
    temperatureMin: round(measured(station, 'temperatureMin', at)! + mild * 0.7 + chance(seed + 3), 1),
    ...(year === LAST_YEAR - 6 && day > 9 && day < 20 ? {} : { rainAmount: wet < 0.66 ? 0 : round((wet - 0.64) * 48, 1) }),
    ...(station.id === 'S-EICH' && depth > 0 ? { snowDepth: depth } : {}),
  };
}

const conditions: C.Condition[] = ['cloudy', 'rain', 'rain', 'partly_cloudy', 'clear', 'clear', 'fog', 'snow', 'cloudy', 'sleet'];
/** The next ten days. The last one lacks the gusts. */
export const forecastDays = (elevation: number): C.ForecastDay[] =>
  conditions.map((condition, i) => ({
    date: addDays(TODAY, i),
    condition,
    temperatureMax: round(8 - (elevation - 500) * 0.0065 + 3 * Math.sin(i), 1),
    temperatureMin: round(1 - (elevation - 500) * 0.0065 + 2 * Math.sin(i + 1), 1),
    rainProbability: [0.35, 0.8, 0.9, 0.2, 0.05, 0, 0.1, 0.7, 0.3, 0.6][i]!,
    rainAmount: [0, 6.4, 12.1, 0, 0, 0, 0, 3.2, 0, 1.8][i]!,
    ...(i === 9 ? {} : { gustMax: round(8 + 5 * Math.sin(i * 1.4), 1) }),
  }));
export const issuedAt = hoursAgo(9);

export const ME = 'Mira Hofer';
const other = 'Jonas Berger';
const valley = { place: 'Seetal', lat: 47.2, lon: 12.1, elevation: 600, radiusKm: 8 };
export const entries: Omit<C.EntryInfo, 'state' | 'now'>[] = [
  { id: 'e1', place: 'Eichberg', lat: 47.44, lon: 13.33, elevation: 470, station: { source: 'dwd-climat', id: '90001' }, month: 2, field: 'sunshineHours', value: 4.3, known: { value: 0.9 }, reason: 'The import seems to have counted half of each day only.', origin: 'Own count', recordedAt: daysAgo(41), recordedBy: ME },
  { id: 'e2', ...valley, month: 7, field: 'temperatureMax', value: 23.8, reason: 'The nearest station is much higher up.', origin: 'Records of the municipality', recordedAt: daysAgo(20), recordedBy: other },
  { id: 'e3', ...valley, month: 7, field: 'rainDayShare', value: 0.52, reason: 'The same gap as for the temperature.', origin: 'Records of the municipality', recordedAt: daysAgo(20), recordedBy: other },
  { id: 'e4', place: 'Eichberg', lat: 47.5, lon: 13.4, elevation: 500, radiusKm: 20, date: addDays(TODAY, 4), field: 'gustMax', value: 29.16667, known: { value: 5 }, reason: 'The weather service warns of a storm.', origin: 'Warning for the region', recordedAt: hoursAgo(2), recordedBy: ME },
  { id: 'e5', place: 'Eichberg', lat: 47.52, lon: 13.45, elevation: 520, station: { source: 'ghcn-daily', id: 'S-EICH' }, month: 7, field: 'rainDayShare', value: 0.12, known: { value: 0.31 }, reason: 'It seemed too high to me.', origin: 'Travel guide', recordedAt: daysAgo(64), recordedBy: other, retractedAt: daysAgo(63), retractedBy: ME, retractionNote: 'The station is right.' },
];

const years = `${LAST_YEAR - 9}-${LAST_YEAR}`;
export const published: Record<string, NonNullable<C.SourceStatus['published']>> = {
  'dwd-climat': { release: years, retrievedAt: daysAgo(30), points: 3100, publishedAt: daysAgo(30) },
  'dwd-mosmix': { release: 'a', issuedAt, retrievedAt: hoursAgo(8), points: 5500, publishedAt: hoursAgo(8), nextExpectedAt: hoursAgo(-4) },
  'ecmwf-open-data': { release: 'b', issuedAt: hoursAgo(12), retrievedAt: hoursAgo(5), points: 370000, publishedAt: hoursAgo(5), nextExpectedAt: hoursAgo(-7) },
  'ghcn-daily': { release: years, retrievedAt: daysAgo(30), points: 31000, publishedAt: daysAgo(30) },
  'ghcn-days': { release: addDays(TODAY, -5), retrievedAt: daysAgo(5), points: 41000, publishedAt: daysAgo(5) },
};

export const intake: C.IntakeInfo[] = [{ id: 21, source: 'ghcn-daily', release: years, tool: 'import', retrievedAt: hoursAgo(1), complete: true, points: 31020, values: 92000 }];
export const deliveries: C.SealedDelivery[] = [
  {
    id: 12, source: 'dwd-climat', release: years, retrievedAt: hoursAgo(3), sealedAt: hoursAgo(2.8), points: 3105, values: 14100, status: 'blocked',
    findings: [
      { code: 'changed_values', severity: 'blocking', count: 412, detail: 'rainDayShare: 412 of 3000 are far from what is published.' },
      { code: 'fewer_values', severity: 'info', count: 3, detail: 'sunshineHours: 1897 instead of 1900.' },
    ],
  },
];
export const decisions: C.DeliveryDecision[] = [
  { id: 11, source: 'dwd-mosmix', release: 'c', at: hoursAgo(2), published: false, byService: true, findings: [{ code: 'fewer_points', severity: 'blocking', count: 2200, detail: '3300 instead of 5500.' }] },
  { id: 10, source: 'ecmwf-open-data', release: 'b', at: hoursAgo(5), published: true, byService: true, findings: [] },
  { id: 9, source: 'dwd-mosmix', release: 'a', at: hoursAgo(8), published: true, byService: true, findings: [] },
  { id: 8, source: 'ghcn-daily', release: years, at: daysAgo(30), published: true, byService: false, by: ME, findings: [] },
  { id: 7, source: 'dwd-climat', release: years, at: daysAgo(30), published: true, byService: false, by: ME, note: 'Compared with the year before.', findings: [] },
];

/** A delivery in which some stations lost most of their days with rain. */
export function changes(field: C.MonthField | null): C.DeliveryChanges {
  const quantity = (name: C.MonthField, count: number, delivered: number, changed: number): C.ComparedQuantity => ({
    field: name, published: count, delivered, both: Math.min(count, delivered), changed, forbids: changed > 0.05 * count,
  });
  const quantities = [quantity('rainAmount', 3050, 3050, 2), quantity('rainDayShare', 3000, 3000, 412), quantity('sunshineHours', 1900, 1897, 0), quantity('temperatureMax', 3060, 3060, 0), quantity('temperatureMin', 3055, 3055, 0)];
  const shown = field ?? 'rainDayShare';
  const changed = quantities.find((q) => q.field === shown)!.changed;
  const with_ = stations.filter((s) => measured(s, shown, 1) !== undefined && s.source === 'dwd-climat');
  const hit = with_.slice(0, Math.min(changed, 14));
  const months = (s: Station, factor: number) => Array.from({ length: 12 }, (_, i) => round(measured(s, shown, i + 1)! * factor, 2));
  return {
    quantities,
    field: shown,
    stations: hit.map((s, i) => ({ id: s.id, name: s.name, lat: s.lat, lon: s.lon, elevation: s.elevation, before: months(s, 1), after: months(s, 0.3 + i * 0.01) })),
    unchanged: with_.filter((s) => !hit.includes(s)).map((s) => [s.lat, s.lon]),
  };
}

import { randomBytes } from 'node:crypto';
import type { IncomingMessage, ServerResponse } from 'node:http';
import type * as C from '../src/api/contracts';
import { addDays, monthsOf } from '../src/domain/days';
import { type PartOfYear, countDays, isPart, MAX_DAYS } from '../src/domain/part-of-year';
import { DAILY, MONTH_FIELDS, kindOf } from '../src/domain/values';
import * as data from './data';
import { type Lang, ME, type Station, TODAY, clock, entries, sentence, stations } from './data';
import { description, tile } from './world';

// Answers the API contract from memory while the UI is developed. It is no second implementation of the rules: they are only
// as good as a screen needs them. A restart of the dev server resets it.

class Problem extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    detail: string,
    readonly retryAfter?: number,
  ) {
    super(detail);
  }
}

type User = 'reader' | 'editor' | 'publisher';
const users: Record<User, C.Permission[]> = { reader: ['read'], editor: ['read', 'edit'], publisher: ['read', 'edit', 'publish'] };

const km = (a: C.Position, b: C.Position) => Math.hypot((b.lon - a.lon) * Math.cos(((a.lat + b.lat) / 2) * (Math.PI / 180)), b.lat - a.lat) * 111.2;
const one = (value: number) => Math.round(value * 10) / 10;
type Asked = C.Position & { elevation?: number };

function asked(query: URLSearchParams): Asked {
  // The platform refuses parameters it does not know.
  if (query.has('name')) throw new Problem(400, 'invalid', "There is no parameter 'name'.");
  const [lat, lon, elevation] = ['lat', 'lon', 'elevation'].map((name) => (query.has(name) ? Number(query.get(name)) : undefined));
  if (lat === undefined || lon === undefined) throw new Problem(400, 'invalid', "A question needs 'lat' and 'lon'.");
  return { lat, lon, ...(elevation === undefined ? {} : { elevation }) };
}
const place = (at: Asked): C.Place => ({ ...at, timeZone: 'Europe/Vienna' });

function origin(at: Asked, s: Station): C.Origin {
  return {
    kind: 'measured', source: s.source, station: s.name, stationId: s.id, lat: s.lat, lon: s.lon, distanceKm: one(km(at, s)), elevation: s.elevation,
    ...(at.elevation === undefined ? {} : { elevationDifference: s.elevation - at.elevation }), ...s.years, recent: s.years.fromYear > 2000,
  };
}
const around = (at: Asked) => stations.filter((s) => km(at, s) <= 50).sort((a, b) => km(at, a) - km(at, b));
const chosen = (at: Asked, field: C.MonthField) =>
  around(at).find((s) => (at.elevation === undefined || Math.abs(s.elevation - at.elevation) <= 300) && data.measured(s, field, 1) !== undefined);

const nearForecast = (at: Asked) => data.forecastPlaces.find((p) => km(at, p) <= 25);
function forecastOrigin(at: Asked): C.ForecastOrigin {
  const near = nearForecast(at);
  return near
    ? { kind: 'place', source: 'dwd-mosmix', pointId: near.id, name: near.name, distanceKm: one(km(at, near)), elevation: near.elevation, elevationDifference: near.elevation - (at.elevation ?? near.elevation), elevationAdjusted: false, issuedAt: data.issuedAt }
    : { kind: 'grid', source: 'ecmwf-open-data', pointId: 'g1', distanceKm: 6.2, elevationAdjusted: true, issuedAt: data.issuedAt };
}

type Raw = (typeof entries)[number];
/** Whether an entry speaks for a place. */
function counts(entry: Raw, at: Asked, field: C.Field): boolean {
  if (entry.retractedAt || entry.field !== field) return false;
  if (entry.radiusKm) return km(entry, at) <= entry.radiusKm;
  return entry.station?.id === (entry.month ? chosen(at, field as C.MonthField)?.id : nearForecast(at)?.id);
}
const entryFor = (at: Asked, field: C.Field, when: { month?: number; date?: string }) =>
  entries.filter((e) => counts(e, at, field) && e.month === when.month && e.date === when.date).sort((a, b) => km(at, a) - km(at, b))[0];
const entered = (e: Raw, at: Asked): C.EnteredValue => ({
  id: e.id, field: e.field, month: e.month, date: e.date, origin: e.origin, radiusKm: e.radiusKm, distanceKm: one(km(at, e)), recordedAt: e.recordedAt,
  station: e.station && stations.find((s) => s.id === e.station!.id)?.name,
});

function imported(at: Asked, field: C.Field, when: { month?: number; date?: string }): C.KnownValue | undefined {
  if (when.month) {
    const station = chosen(at, field as C.MonthField);
    return station && { value: data.measured(station, field as C.MonthField, when.month) };
  }
  const day = data.forecastDays(at.elevation ?? 500).find((d) => d.date === when.date);
  const value = day?.[field as C.DayField];
  return value === undefined ? undefined : field === 'condition' ? { condition: value as C.Condition } : { value: value as number };
}

function info(e: Raw, people: boolean): C.EntryInfo {
  const now = imported(e, e.field, e);
  const known = e.known?.value ?? e.value;
  const far = kindOf(e.field, !!e.date);
  const review = !e.retractedAt && far && now?.value !== undefined && known !== undefined && !kept.has(e.id) && Math.abs(now.value - known) * far.factor > far.far && !e.date;
  const { recordedBy, retractedBy, ...rest } = e;
  return { ...rest, now, state: e.retractedAt ? 'retracted' : review ? 'review' : 'current', ...(people ? { recordedBy, retractedBy } : {}) };
}
const kept = new Set<string>();

const spoken = (query: URLSearchParams): Lang => (query.get('lang') === 'de' ? 'de' : 'en');

function year(at: Asked, lang: Lang): C.ClimateAnswer {
  const origins = Object.fromEntries(MONTH_FIELDS.flatMap((field) => { const s = chosen(at, field); return s ? [[field, origin(at, s)]] : []; }));
  const months = Array.from({ length: 12 }, (_, i) => {
    const values = Object.fromEntries(MONTH_FIELDS.map((field) => [field, (entryFor(at, field, { month: i + 1 }) ?? imported(at, field, { month: i + 1 }))?.value]));
    return { month: i + 1, values: { ...values, dayLength: 12, text: sentence(values, lang) } as C.TypicalValues };
  });
  const mine = MONTH_FIELDS.flatMap((field) => months.flatMap(({ month }) => entryFor(at, field, { month }) ?? []));
  return { place: place(at), months, origins, entries: mine.map((e) => entered(e, at)), notes: [], sources: data.sources.filter((s) => s.kind === 'typical') };
}

const elevationUnknown: Record<Lang, string> = {
  en: 'Without an elevation in the question nobody checked whether the stations are at a similar height. In the mountains the values can be far off.',
  de: 'Ohne Höhe in der Frage ist nicht geprüft, ob die Stationen ähnlich hoch liegen. Im Gebirge können die Werte weit daneben liegen.',
};

function weather(query: URLSearchParams): C.WeatherAnswer {
  const at = asked(query);
  const [from, until] = [query.get('from')!, query.get('until')!];
  const fields = [...Object.keys(DAILY), 'condition'] as C.DayField[];
  const days = data.forecastDays(at.elevation ?? 500).filter((d) => d.date >= from && d.date <= until);
  const mine = days.flatMap((d) => fields.flatMap((field) => entryFor(at, field, { date: d.date }) ?? []));
  for (const day of days) for (const e of mine) if (e.date === day.date) Object.assign(day, { [e.field]: e.condition ?? e.value });
  const first = [from, addDays(TODAY, 10)].sort()[1]!;
  const lang = spoken(query);
  const climate = year(at, lang);
  const parts = first <= until ? monthsOf(first, until).map((month) => climate.months[month - 1]!.values) : [];
  const mean = (field: C.MonthField) => {
    const values = parts.map((p) => p[field]).filter((v) => v !== undefined);
    return values.length === parts.length ? Number((values.reduce((a, b) => a + b, 0) / values.length).toFixed(field === 'rainDayShare' ? 2 : field === 'rainAmount' ? 0 : 1)) : undefined;
  };
  const means = Object.fromEntries(MONTH_FIELDS.map((f) => [f, mean(f)]));
  return {
    place: place(at),
    forecast: days.length ? { days, origins: Object.fromEntries(fields.map((f) => [f, forecastOrigin(at)])), entries: mine.map((e) => entered(e, at)) } : undefined,
    typical: parts.length ? { from: first, until, values: { ...means, dayLength: 9, text: sentence(means, lang) }, origins: climate.origins, entries: [] } : undefined,
    notes: at.elevation === undefined ? [{ code: 'elevation_unknown', text: elevationUnknown[lang] }] : [],
    sources: data.sources.filter((s) => s.kind !== 'history'),
  };
}

/** The dates of the days that begin in a year. */
function datesIn(year: number, { from, until }: PartOfYear): string[] {
  const last = `${year + (until < from ? 1 : 0)}-${until}`;
  const dates: string[] = [];
  // 29 February becomes 1 March in most years, which may be after the last day.
  for (let date = addDays(`${year}-${from}`, 0); date <= last; date = addDays(date, 1)) dates.push(date);
  return dates;
}

function history(query: URLSearchParams): C.HistoryAnswer {
  const at = asked(query);
  const [from, until] = [query.get('from'), query.get('until')];
  if (!isPart(from) || !isPart(until)) throw new Problem(400, 'invalid', "'from' and 'until' are a month and a day, such as 12-24.");
  const part = { from, until };
  if (countDays(part) > MAX_DAYS) throw new Problem(400, 'invalid', `At most ${MAX_DAYS} days at once.`);
  const lang = spoken(query);
  const running = Number(TODAY.slice(0, 4));
  const station = around(at).find((s) => s.source === 'ghcn-daily' && (at.elevation === undefined || Math.abs(s.elevation - at.elevation) <= 300));

  const highest = (values: (C.MeasuredValue | undefined)[], sign = 1) => values.filter((v) => v !== undefined).sort((a, b) => sign * (b.value - a.value) || b.date.localeCompare(a.date))[0];
  const inYear = (year: number): C.HistoryYear => {
    const dates = datesIn(year, part);
    const days = dates.map((date) => ({ date, ...(station && data.onDay(station, date)) }));
    const known = (field: C.HistoryField) => days.flatMap(({ date, [field]: value }) => (value === undefined ? [] : [{ date, value }]));
    const [warm, cold, rain, snow] = (['temperatureMax', 'temperatureMin', 'rainAmount', 'snowDepth'] as const).map(known) as [C.MeasuredValue[], C.MeasuredValue[], C.MeasuredValue[], C.MeasuredValue[]];
    const enough = (values: C.MeasuredValue[]) => values.length > 0 && values.length >= (dates.length < 10 ? dates.length : dates.length - Math.floor(dates.length / 10));
    const sum = (values: C.MeasuredValue[]) => values.reduce((all, v) => all + v.value, 0);
    return {
      year, from: dates[0]!, until: dates.at(-1)!, days,
      temperatureMax: enough(warm) ? one(sum(warm) / warm.length) : undefined, temperatureMin: enough(cold) ? one(sum(cold) / cold.length) : undefined,
      rainAmount: enough(rain) ? one(sum(rain)) : undefined, rainDays: enough(rain) ? rain.filter((v) => v.value >= 1).length : undefined,
      snowDepth: highest(snow)?.value, warmest: highest(warm), coldest: highest(cold, -1), wettest: highest(rain.filter((v) => v.value > 0)),
    };
  };
  const years = Array.from({ length: 10 }, (_, i) => running - 10 + i).filter((year) => datesIn(year, part).length).map(inYear);
  const now = datesIn(running, part).length ? inYear(running) : undefined;
  const mean = (field: 'temperatureMax' | 'temperatureMin' | 'rainAmount' | 'rainDays') => {
    const values = years.map((y) => y[field]).filter((v) => v !== undefined);
    return values.length ? one(values.reduce((a, b) => a + b, 0) / values.length) : undefined;
  };
  const origins = Object.fromEntries((['temperatureMax', 'temperatureMin', 'rainAmount', 'snowDepth'] as const).flatMap((field) => {
    const count = years.filter((y) => y[field] !== undefined).length;
    if (!station || count < 3) return [];
    return [[field, { ...origin(at, station), source: 'ghcn-days', completeYears: count, measuredUntil: data.MEASURED_UNTIL }]];
  })) as C.HistoryAnswer['origins'];
  const gaps = years.filter((y) => y.rainAmount === undefined).map((y) => y.year).join(', ');
  const note = (code: string, en: string, de: string): C.Note => ({ code, text: lang === 'de' ? de : en });
  const last = data.MEASURED_UNTIL;
  const lastDe = last.split('-').reverse().join('.');
  return {
    place: place(at), from, until, firstYear: running - 10, lastYear: running - 1, years, runningYear: now?.warmest && now,
    average: { temperatureMax: mean('temperatureMax'), temperatureMin: mean('temperatureMin'), rainAmount: mean('rainAmount'), rainDays: mean('rainDays') },
    extremes: { warmest: highest(years.map((y) => y.warmest)), coldest: highest(years.map((y) => y.coldest), -1), wettest: highest(years.map((y) => y.wettest)), deepestSnow: highest(years.flatMap((y) => y.days!.map((d) => (d.snowDepth ? { date: d.date, value: d.snowDepth } : undefined)))) },
    origins,
    notes: !station ? [] : [
      ...(now?.warmest
        ? [note('running_year', `${running} is there to compare. It counts neither for the average nor for the extremes. The last measured day is ${last}.`, `${running} steht zum Vergleich dabei und zählt weder zum Durchschnitt noch zu den Höchstwerten. Der letzte gemessene Tag ist der ${lastDe}.`)]
        : now ? [note('running_year_missing', `There are no measured values of these days in ${running} yet. The last measured day is ${last}.`, `Für ${running} gibt es an diesen Tagen noch keine gemessenen Werte. Der letzte gemessene Tag ist der ${lastDe}.`)] : []),
      ...(gaps ? [note('incomplete_years', `Days are missing in ${gaps}. Without enough days a year has no average and no sum, but its highest and lowest values count.`, `In ${gaps} fehlen Tage. Ohne genug Tage hat ein Jahr keinen Mittelwert und keine Summe, seine höchsten und tiefsten Werte zählen aber.`)] : []),
      ...(at.elevation === undefined ? [{ code: 'elevation_unknown', text: elevationUnknown[lang] }] : []),
    ],
    sources: data.sources.filter((s) => s.kind === 'history'),
  };
}

function value(query: URLSearchParams, people: boolean): C.ValueAnswer {
  const at = asked(query);
  const field = query.get('field') as C.Field;
  const when = query.has('month') ? { month: Number(query.get('month')) } : { date: query.get('date')! };
  const station = when.month ? chosen(at, field as C.MonthField) : undefined;
  const entry = entryFor(at, field, when);
  return {
    place: place(at), field, ...when, imported: imported(at, field, when),
    measured: station && origin(at, station),
    forecast: when.date ? forecastOrigin(at) : undefined,
    entry: entry && info(entry, people),
    past: entries.filter((e) => e.retractedAt && e.field === field && e.month === when.month && e.date === when.date && km(at, e) <= (e.radiusKm ?? 8)).map((e) => info(e, people)),
    nearby: when.month
      ? around(at).filter((s) => s !== station).flatMap((s) => { const v = data.measured(s, field as C.MonthField, when.month!); return v === undefined ? [] : [{ value: v, origin: origin(at, s) }]; }).slice(0, 4)
      : [],
    sources: data.sources,
  };
}

function enter(body: C.EnterValue): C.EntryInfo {
  const at = body.station ? (stations.find((s) => s.id === body.station!.id) ?? data.forecastPlaces.find((p) => p.id === body.station!.id)!) : (body as C.Position);
  const there = entries.find((e) => !e.retractedAt && e.field === body.field && e.month === body.month && e.date === body.date && (body.station ? e.station?.id === body.station.id : !!e.radiusKm && km(e, at) < 0.001));
  if (there?.id !== body.replaces) throw new Problem(409, 'conflict', "Somebody entered a value there already. Name it in 'replaces' to put yours in its place.");
  if (there) Object.assign(there, { retractedAt: clock().toISOString(), retractedBy: ME });
  const rest = { ...body, replaces: undefined };
  const entry = { ...rest, id: `e${entries.length + 1}`, lat: at.lat, lon: at.lon, elevation: body.elevation ?? (at as Asked).elevation, known: imported(at, body.field, body), recordedAt: clock().toISOString(), recordedBy: ME };
  entries.unshift(entry);
  return info(entry, true);
}

function counting(id: string): Raw {
  const entry = entries.find((e) => e.id === id && !e.retractedAt);
  if (!entry) throw new Problem(409, 'conflict', 'The entry does not count any more.');
  return entry;
}

function search(query: URLSearchParams): C.ClimateSearchAnswer {
  const month = Number(query.get('month'));
  const center = query.has('lat') ? asked(query) : null;
  const limits = MONTH_FIELDS.map((field) => {
    const name = field.charAt(0).toUpperCase() + field.slice(1);
    return { field, min: Number(query.get(`min${name}`) ?? -Infinity), max: Number(query.get(`max${name}`) ?? Infinity), needed: query.has(`min${name}`) || query.has(`max${name}`) };
  });
  const allowed = stations.filter((s) => (!center || km(center, s) <= Number(query.get('radiusKm'))) && limits.every(({ field, min, max }) => { const v = data.measured(s, field, month); return v === undefined || (v >= min && v <= max); }));
  const fitting = allowed.filter((s) => limits.every(({ field, needed }) => !needed || data.measured(s, field, month) !== undefined));
  const unknown = allowed.filter((s) => !fitting.includes(s));
  const sort = query.get('sort') ?? 'distance';
  const key = (s: Station) => (sort === 'distance' ? km(center!, s) : (sort.startsWith('-') ? -1 : 1) * (data.measured(s, sort.replace('-', '') as C.MonthField, month) ?? 9999));
  return {
    month,
    results: [...fitting].sort((a, b) => key(a) - key(b)).slice(0, Number(query.get('limit'))).map((s) => {
      const values = Object.fromEntries(MONTH_FIELDS.map((f) => [f, data.measured(s, f, month)]));
      return {
        station: s.name, stationId: s.id, source: s.source, lat: s.lat, lon: s.lon, elevation: s.elevation, distanceKm: center ? one(km(center, s)) : undefined,
        values: { ...values, dayLength: 12, text: sentence(values, spoken(query)) },
        years: Object.fromEntries(MONTH_FIELDS.map((f) => [f, { ...s.years, recent: s.years.fromYear > 2000 }])), entries: [], nearby: s.id === 'S-EICH' ? 1 : 0,
      };
    }),
    stations: fitting.length,
    unknown: unknown.length,
    notes: [],
    sources: data.sources.filter((s) => s.kind === 'typical'),
    positions: { fitting: fitting.map((s) => [s.lat, s.lon]), unknown: unknown.map((s) => [s.lat, s.lon]) },
  };
}

function find(q: string): C.PlacesAnswer {
  const towns: C.FoundPlace[] = [
    { kind: 'place', name: 'Eichberg', detail: 'Bezirk Mitte, AT', lat: 47.5, lon: 13.4 },
    { kind: 'place', name: 'Seetal', detail: 'AT', lat: 47.2, lon: 12.1 },
  ];
  const all: C.FoundPlace[] = [...towns, ...data.forecastPlaces.map((p) => ({ kind: 'forecast_place' as const, name: p.name, lat: p.lat, lon: p.lon, elevation: p.elevation })), ...stations.map((s) => ({ kind: 'station' as const, name: s.name, lat: s.lat, lon: s.lon, elevation: s.elevation }))];
  return { places: all.filter((p) => p.name.toLowerCase().includes(q.trim().toLowerCase())).slice(0, 12), catalog: 'answered' };
}

function decide(id: number, publish: boolean, body: { force?: boolean; note?: string }): C.SealedDelivery {
  const delivery = delivered(id);
  if (publish && delivery.status === 'blocked' && !(body.force && body.note)) throw new Problem(409, 'conflict', 'The findings speak against it.');
  Object.assign(delivery, { status: publish ? 'published' : 'rejected', decidedBy: ME, decisionNote: body.note });
  data.decisions.unshift({ id, source: delivery.source, release: delivery.release, at: clock().toISOString(), published: publish, byService: false, by: ME, note: body.note, findings: delivery.findings });
  return delivery;
}
function delivered(id: number): C.SealedDelivery {
  const delivery = data.deliveries.find((d) => d.id === id);
  if (!delivery) throw new Problem(404, 'not_found', `There is no delivery ${id}.`);
  return delivery;
}

/** Signs in as the user, or out with `nobody`. */
class Session {
  constructor(readonly user: string) {}
}

const CODE = '123456';
const challenge = () => randomBytes(32).toString('base64url');

/** The sign-in. `123456` is the code of everybody, and any passkey will do. */
const steps: Record<string, (body: { email?: string; code?: string }) => unknown> = {
  'GET /auth/options': (): C.SignInOptions => ({ ownPage: true }),
  'POST /auth/code': ({ email }) => {
    if (email!.startsWith('often@')) throw new Problem(429, 'rate_limited', 'Too many attempts. Try again later.', 720);
    return null;
  },
  'POST /auth/code/redeem': ({ email, code }) => {
    if (code !== CODE) throw new Problem(400, 'code_invalid', 'The provider did not accept this. It may be used or too old.');
    if (email!.startsWith('careful@')) throw new Problem(400, 'second_factor', 'This account needs a second factor. The page of the provider asks for it.');
    return new Session(email!.split('@')[0]! in users ? email!.split('@')[0]! : 'reader');
  },
  'POST /auth/passkey/begin': (): C.PasskeyCeremony<PublicKeyCredentialRequestOptionsJSON> => ({
    ceremonyId: 'use',
    options: { challenge: challenge(), rpId: 'localhost', userVerification: 'required', allowCredentials: [] },
  }),
  'POST /auth/passkey': () => new Session('editor'),
  'POST /auth/passkeys/begin': (): C.PasskeyCeremony<PublicKeyCredentialCreationOptionsJSON> => ({
    ceremonyId: 'new',
    options: {
      challenge: challenge(),
      rp: { id: 'localhost', name: 'Samples' },
      user: { id: randomBytes(16).toString('base64url'), name: 'sam@example.org', displayName: 'Sam Probe' },
      pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
      authenticatorSelection: { residentKey: 'required', userVerification: 'required' },
    },
  }),
  'POST /auth/passkeys': () => null,
  'POST /auth/sign-out': () => new Session('nobody'),
};

interface Call {
  params: string[];
  query: URLSearchParams;
  body: never;
  origin: string;
  user: User;
  signedIn: boolean;
  may: (permission: C.Permission) => boolean;
}
const routes: [method: string, path: RegExp, needs: C.Permission | null, handler: (call: Call) => unknown][] = [
  ['GET', /^\/me$/, null, ({ origin: at, may, user, signedIn }): C.MeAnswer => ({ id: user, name: ME, permissions: users.publisher.filter(may), signIn: signedIn ? 'oidc' : 'development', passkeys: signedIn, map: { tilesUrl: `${at}/mock-map.json` } })],
  ['GET', /^\/reference$/, 'read', () => ({ sources: data.sources })],
  ['GET', /^\/places$/, 'read', ({ query }) => find(query.get('q')!)],
  ['GET', /^\/weather$/, 'read', ({ query }) => weather(query)],
  ['GET', /^\/history$/, 'read', ({ query }) => history(query)],
  ['GET', /^\/climate$/, 'read', ({ query }) => year(asked(query), spoken(query))],
  ['GET', /^\/climate\/search$/, 'read', ({ query }) => search(query)],
  ['GET', /^\/values$/, 'read', ({ query, may }) => value(query, may('edit'))],
  ['GET', /^\/entries$/, 'read', ({ query, may }): C.EntryList => {
    const all = entries.map((e) => info(e, may('edit')));
    const past = all.filter((e) => e.state === 'retracted');
    return { entries: query.get('past') === 'true' ? past : all.filter((e) => !past.includes(e)), current: all.length - past.length, past: past.length, review: all.filter((e) => e.state === 'review').length };
  }],
  ['POST', /^\/entries$/, 'edit', ({ body }) => enter(body)],
  ['POST', /^\/entries\/([^/]+)\/retract$/, 'edit', ({ params, body }) => info(Object.assign(counting(params[0]!), { retractedAt: clock().toISOString(), retractedBy: ME, retractionNote: (body as { note?: string }).note }), true)],
  ['POST', /^\/entries\/([^/]+)\/keep$/, 'edit', ({ params }) => { kept.add(params[0]!); return info(counting(params[0]!), true); }],
  ['GET', /^\/sources$/, 'read', ({ may }): C.SourcesAnswer => ({
    sources: data.sources.map((source) => ({ source, published: data.published[source.key], overdue: false, refused: source.key === 'dwd-mosmix', licenseCheckedOn: TODAY })),
    decisions: data.decisions.map((d) => (may('edit') ? d : { ...d, by: undefined, note: undefined })),
  })],
  ['GET', /^\/intake$/, 'publish', () => data.intake],
  ['POST', /^\/intake\/(\d+)\/seal$/, 'publish', ({ params }) => {
    const [delivery] = data.intake.splice(data.intake.findIndex((i) => i.id === Number(params[0])), 1) as [C.IntakeInfo];
    const sealed: C.SealedDelivery = { id: 13, source: delivery.source, release: delivery.release, retrievedAt: delivery.retrievedAt, sealedAt: clock().toISOString(), points: 31020, values: 92000, status: 'checked', findings: [] };
    data.deliveries.unshift(sealed);
    return sealed;
  }],
  ['GET', /^\/deliveries$/, 'publish', () => data.deliveries],
  ['GET', /^\/deliveries\/(\d+)$/, 'publish', ({ params }) => delivered(Number(params[0]))],
  ['GET', /^\/deliveries\/(\d+)\/changes$/, 'publish', ({ params, query }) => {
    if (!['checked', 'blocked'].includes(delivered(Number(params[0])).status)) throw new Problem(409, 'conflict', 'The delivery is decided already.');
    return data.changes(query.get('field') as C.MonthField | null);
  }],
  ['POST', /^\/deliveries\/(\d+)\/publish$/, 'publish', ({ params, body }) => decide(Number(params[0]), true, body)],
  ['POST', /^\/deliveries\/(\d+)\/reject$/, 'publish', ({ params, body }) => decide(Number(params[0]), false, body)],
];

async function readBody(request: IncomingMessage): Promise<never> {
  let text = '';
  for await (const chunk of request) text += chunk;
  return (text ? JSON.parse(text) : {}) as never;
}

async function respond(request: IncomingMessage, response: ServerResponse, next: () => void): Promise<void> {
  const at = `http://${request.headers.host}`;
  const url = new URL(request.url ?? '/', at);
  if (url.pathname === '/mock-map.json') {
    response.setHeader('Content-Type', 'application/json').end(JSON.stringify(description(at)));
    return;
  }
  const [, z, x, y] = /^\/mock-map\/(\d+)\/(\d+)\/(\d+)\.pbf$/.exec(url.pathname) ?? [];
  if (z && x && y) {
    response.setHeader('Content-Type', 'application/x-protobuf').end(tile(Number(z), Number(x), Number(y)));
    return;
  }
  const answerStep = steps[`${request.method} ${url.pathname}`];
  if (!answerStep && !url.pathname.startsWith('/api/v1/')) return next();

  const send = (status: number, body: unknown, type = 'application/json') => {
    response.statusCode = status;
    response.setHeader('Content-Type', type).end(body === null ? '' : JSON.stringify(body));
  };
  try {
    if (request.method !== 'GET' && request.headers['x-wkp-request'] !== '1') throw new Problem(403, 'forbidden', 'The header X-WKP-Request is missing.');
    if (answerStep) {
      const result = answerStep(await readBody(request));
      if (!(result instanceof Session)) return send(result === null ? 204 : 200, result);
      response.setHeader('Set-Cookie', `mock-user=${result.user}; Path=/`);
      return send(204, null);
    }
    const path = url.pathname.slice('/api/v1'.length);
    const cookie = /mock-user=(\w+)/.exec(request.headers.cookie ?? '')?.[1];
    if (cookie === 'nobody') throw new Problem(401, 'unauthenticated', 'Nobody is signed in.');
    // Without the cookie somebody is there who may do everything, as in development.
    const user = (cookie ?? 'publisher') as User;
    const may = (permission: C.Permission) => users[user].includes(permission);
    for (const [method, pattern, needs, handler] of routes) {
      const match = pattern.exec(path);
      if (!match || method !== request.method) continue;
      if (needs && !may(needs)) throw new Problem(403, 'forbidden', `This needs the permission '${needs}'.`);
      return send(200, handler({ params: match.slice(1), query: url.searchParams, body: await readBody(request), origin: at, user, signedIn: cookie !== undefined, may }));
    }
    throw new Problem(404, 'not_found', `${request.method} ${path} is not part of the API.`);
  } catch (error) {
    if (!(error instanceof Problem)) throw error;
    if (error.retryAfter) response.setHeader('Retry-After', error.retryAfter);
    send(error.status, { status: error.status, code: error.code, detail: error.message }, 'application/problem+json');
  }
}

export function handle(request: IncomingMessage, response: ServerResponse, next: (error?: unknown) => void): void {
  respond(request, response, next).catch(next);
}

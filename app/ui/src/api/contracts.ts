// The contract of `/api/v1`. The platform leaves out what is unknown, so everything optional may be missing.

export type Permission = 'read' | 'edit' | 'publish';
export type MonthField = 'temperatureMax' | 'temperatureMin' | 'rainDayShare' | 'rainAmount' | 'sunshineHours';
export type DayField = 'temperatureMax' | 'temperatureMin' | 'condition' | 'rainProbability' | 'rainAmount' | 'gustMax';
export type Field = MonthField | DayField;
/** What stations measure on a day. */
export type HistoryField = 'temperatureMax' | 'temperatureMin' | 'rainAmount' | 'snowDepth';
export type Condition = 'clear' | 'partly_cloudy' | 'cloudy' | 'fog' | 'rain' | 'sleet' | 'snow' | 'thunderstorm';

export interface Position {
  lat: number;
  lon: number;
}

export interface MapSettings {
  tilesUrl: string;
  glyphsUrl?: string;
}

export interface SignInOptions {
  /** Whether this page asks for a code or a passkey itself. Otherwise `/auth/sign-in` leads to the provider. */
  ownPage: boolean;
}

/** What the browser needs for one use of a passkey, in the JSON of WebAuthn. */
export interface PasskeyCeremony<T> {
  ceremonyId: string;
  options: T;
}

export interface MeAnswer {
  /** Tells apart people of the same name. */
  id: string;
  name: string;
  permissions: Permission[];
  signIn: 'oidc' | 'development';
  /** Whether this session can set up a passkey here. */
  passkeys: boolean;
  map: MapSettings;
  agentAddress?: string;
}

export interface SourceInfo {
  key: string;
  name: string;
  kind: 'forecast' | 'typical' | 'history';
  license: string;
  licenseUrl: string;
  attribution?: string;
  modification?: string;
}

export interface ReferenceAnswer {
  sources: SourceInfo[];
}

export interface Place extends Position {
  elevation?: number;
  timeZone: string;
}

export interface Note {
  code: string;
  text: string;
}

/** Where a typical value is from. */
export interface Origin extends Position {
  kind: 'measured';
  source: string;
  station: string;
  stationId: string;
  distanceKm: number;
  elevation?: number;
  elevationDifference?: number;
  fromYear: number;
  untilYear: number;
  years: number;
  recent: boolean;
}

export interface ForecastOrigin {
  kind: 'place' | 'grid';
  source: string;
  pointId: string;
  name?: string;
  distanceKm: number;
  elevation?: number;
  elevationDifference?: number;
  elevationAdjusted: boolean;
  issuedAt: string;
  nextExpectedAt?: string;
}

/** A value of a person in an answer. */
export interface EnteredValue {
  id: string;
  field: Field;
  month?: number;
  date?: string;
  origin: string;
  station?: string;
  radiusKm?: number;
  distanceKm: number;
  recordedAt: string;
}

export type TypicalValues = Partial<Record<MonthField, number>> & { dayLength: number; text?: string };

export interface ForecastDay {
  date: string;
  condition?: Condition;
  temperatureMax?: number;
  temperatureMin?: number;
  rainProbability?: number;
  rainAmount?: number;
  /** Metres per second. */
  gustMax?: number;
}

export interface WeatherAnswer {
  place: Place;
  forecast?: { days: ForecastDay[]; origins: Partial<Record<DayField, ForecastOrigin>>; entries: EnteredValue[] };
  typical?: { from: string; until: string; values: TypicalValues; origins: Partial<Record<MonthField, Origin>>; entries: EnteredValue[] };
  notes: Note[];
  sources: SourceInfo[];
}

export interface ClimateAnswer {
  place: Place;
  months: { month: number; values: TypicalValues }[];
  origins: Partial<Record<MonthField, Origin>>;
  entries: EnteredValue[];
  notes: Note[];
  sources: SourceInfo[];
}

export interface MeasuredValue {
  date: string;
  value: number;
}

/** The days of the question in one year. The temperatures are averages, the rain is a sum, and the snow is the deepest. */
export interface HistoryYear extends Partial<Record<HistoryField, number>> {
  /** The one of the first day. */
  year: number;
  from: string;
  until: string;
  rainDays?: number;
  warmest?: MeasuredValue;
  coldest?: MeasuredValue;
  wettest?: MeasuredValue;
  days?: ({ date: string } & Partial<Record<HistoryField, number>>)[];
}

export interface HistoryOrigin extends Position {
  source: string;
  station: string;
  stationId: string;
  distanceKm: number;
  elevation?: number;
  elevationDifference?: number;
  completeYears: number;
  measuredUntil: string;
}

export interface HistoryAnswer {
  place: Place;
  /** Month and day, such as 12-24. */
  from: string;
  until: string;
  firstYear: number;
  lastYear: number;
  years: HistoryYear[];
  runningYear?: HistoryYear;
  average: { temperatureMax?: number; temperatureMin?: number; rainAmount?: number; rainDays?: number };
  extremes: { warmest?: MeasuredValue; coldest?: MeasuredValue; wettest?: MeasuredValue; deepestSnow?: MeasuredValue };
  origins: Partial<Record<HistoryField, HistoryOrigin>>;
  notes: Note[];
  sources: SourceInfo[];
}

export interface ReferenceYears {
  fromYear: number;
  untilYear: number;
  years: number;
  recent: boolean;
}

export interface ClimateResult extends Position {
  station: string;
  stationId: string;
  source: string;
  elevation?: number;
  distanceKm?: number;
  values: TypicalValues;
  years: Partial<Record<MonthField, ReferenceYears>>;
  entries: EnteredValue[];
  nearby: number;
}

/** Latitude and longitude. */
export type Spot = [lat: number, lon: number];

export interface ClimateSearchAnswer {
  month: number;
  results: ClimateResult[];
  stations: number;
  unknown: number;
  notes: Note[];
  sources: SourceInfo[];
  positions?: { fitting: Spot[]; unknown: Spot[] };
}

/** One of the two is there. */
export interface KnownValue {
  value?: number;
  condition?: Condition;
}

export interface StationReference {
  source: string;
  id: string;
}

export interface EntryInfo extends Position, KnownValue {
  id: string;
  state: 'current' | 'review' | 'expired' | 'retracted';
  place?: string;
  elevation?: number;
  station?: StationReference;
  radiusKm?: number;
  month?: number;
  date?: string;
  field: Field;
  reason: string;
  origin: string;
  known?: KnownValue;
  now?: KnownValue;
  recordedAt: string;
  recordedBy?: string;
  retractedAt?: string;
  retractedBy?: string;
  retractionNote?: string;
}

export interface EntryList {
  entries: EntryInfo[];
  current: number;
  past: number;
  review: number;
}

export interface EnterValue extends KnownValue {
  field: Field;
  reason: string;
  origin: string;
  month?: number;
  date?: string;
  station?: StationReference;
  lat?: number;
  lon?: number;
  elevation?: number;
  radiusKm?: number;
  place?: string;
  replaces?: string;
}

export interface NearbyValue {
  value: number;
  origin: Origin;
}

export interface ValueAnswer {
  place: Place;
  field: Field;
  month?: number;
  date?: string;
  imported?: KnownValue;
  measured?: Origin;
  forecast?: ForecastOrigin;
  entry?: EntryInfo;
  past: EntryInfo[];
  nearby: NearbyValue[];
  sources: SourceInfo[];
}

export interface FoundPlace extends Position {
  kind: 'place' | 'station' | 'forecast_place';
  name: string;
  detail?: string;
  elevation?: number;
}

export interface PlacesAnswer {
  places: FoundPlace[];
  catalog: 'none' | 'answered' | 'unavailable';
}

export interface Finding {
  code: string;
  severity: 'info' | 'warning' | 'blocking';
  count: number;
  detail?: string;
}

export interface SourceStatus {
  source: SourceInfo;
  published?: { release: string; issuedAt?: string; retrievedAt: string; points: number; publishedAt: string; nextExpectedAt?: string };
  overdue: boolean;
  refused: boolean;
  licenseCheckedOn: string;
}

export interface DeliveryDecision {
  id: number;
  source: string;
  release: string;
  at: string;
  published: boolean;
  byService: boolean;
  by?: string;
  note?: string;
  findings: Finding[];
}

export interface SourcesAnswer {
  sources: SourceStatus[];
  decisions: DeliveryDecision[];
}

export interface IntakeInfo {
  id: number;
  source: string;
  release: string;
  tool: string;
  retrievedAt: string;
  complete: boolean;
  points?: number;
  values?: number;
}

export interface SealedDelivery {
  id: number;
  source: string;
  release: string;
  retrievedAt: string;
  sealedAt: string;
  points: number;
  values: number;
  status: 'checked' | 'blocked' | 'published' | 'rejected';
  findings: Finding[];
  decidedBy?: string;
  decisionNote?: string;
}

export interface ComparedQuantity {
  field: MonthField | HistoryField;
  published: number;
  delivered: number;
  both: number;
  changed: number;
  forbids: boolean;
}

export interface ChangedStation extends Position {
  id: string;
  name: string;
  elevation?: number;
  before: number[];
  after: number[];
}

export interface DeliveryChanges {
  quantities: ComparedQuantity[];
  field?: MonthField;
  stations: ChangedStation[];
  unchanged: Spot[];
}

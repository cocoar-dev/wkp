import type * as C from './contracts';

/** An answer of the API that is no success. `code` is one of the codes of the contract or `http_<status>`. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly detail: string | null,
  ) {
    super(detail ?? code);
  }
}

export type Query = Record<string, string | number | boolean | null | undefined>;

async function request<T>(method: string, path: string, options: { query?: Query; body?: object; signal?: AbortSignal } = {}): Promise<T> {
  const query = new URLSearchParams();
  for (const [name, value] of Object.entries(options.query ?? {})) {
    if (value !== null && value !== undefined && value !== '') query.set(name, String(value));
  }
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (method !== 'GET') headers['X-WKP-Request'] = '1';
  if (options.body) headers['Content-Type'] = 'application/json';

  let response: Response;
  try {
    response = await fetch(`${path}${query.size ? `?${query}` : ''}`, { method, headers, body: options.body && JSON.stringify(options.body), signal: options.signal });
  } catch (error) {
    if (options.signal?.aborted) throw error;
    throw new ApiError(0, 'unreachable', null);
  }
  const text = await response.text();
  let content: unknown = null;
  try {
    content = text ? JSON.parse(text) : null;
  } catch {
    // A proxy in between answers with HTML. The status says enough.
  }
  if (response.ok) return content as T;
  const problem = content as { code?: string; detail?: string } | null;
  throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.detail ?? null);
}

const get = <T>(path: string, query?: Query, signal?: AbortSignal) => request<T>('GET', `/api/v1${path}`, { query, signal });
const post = <T>(path: string, body: object = {}) => request<T>('POST', `/api/v1${path}`, { body });

export interface PlaceQuestion {
  lat: number;
  lon: number;
  elevation?: number | null;
}

/** The platform refuses what it does not know, such as the name that a place has here. */
const at = ({ lat, lon, elevation }: PlaceQuestion): Query => ({ lat, lon, elevation });

/** A month from 1 to 12, or a date. */
export type When = { month: number; date?: undefined } | { date: string; month?: undefined };

export const api = {
  me: () => get<C.MeAnswer>('/me'),
  reference: () => get<C.ReferenceAnswer>('/reference'),
  places: (q: string, signal?: AbortSignal) => get<C.PlacesAnswer>('/places', { q }, signal),
  weather: (place: PlaceQuestion, from: string, until: string, lang: string) => get<C.WeatherAnswer>('/weather', { ...at(place), from, until, lang }),
  climate: (place: PlaceQuestion, lang: string) => get<C.ClimateAnswer>('/climate', { ...at(place), lang }),
  search: (question: Query) => get<C.ClimateSearchAnswer>('/climate/search', question),
  value: (place: PlaceQuestion, field: C.Field, when: When) => get<C.ValueAnswer>('/values', { ...at(place), field, ...when }),
  entries: (past = false) => get<C.EntryList>('/entries', { past }),
  enter: (body: C.EnterValue) => post<C.EntryInfo>('/entries', body),
  retract: (id: string, note?: string) => post<C.EntryInfo>(`/entries/${id}/retract`, { note }),
  keep: (id: string) => post<C.EntryInfo>(`/entries/${id}/keep`),
  sources: () => get<C.SourcesAnswer>('/sources'),
  intake: () => get<C.IntakeInfo[]>('/intake'),
  seal: (id: number) => post<C.SealedDelivery>(`/intake/${id}/seal`),
  deliveries: () => get<C.SealedDelivery[]>('/deliveries'),
  delivery: (id: number) => get<C.SealedDelivery>(`/deliveries/${id}`),
  changes: (id: number, field?: C.MonthField) => get<C.DeliveryChanges>(`/deliveries/${id}/changes`, { field }),
  publish: (id: number, force: boolean, note?: string) => post<C.SealedDelivery>(`/deliveries/${id}/publish`, { force, note }),
  reject: (id: number, note: string) => post<C.SealedDelivery>(`/deliveries/${id}/reject`, { note }),
  signOut: () => request<null>('POST', '/auth/sign-out'),
};

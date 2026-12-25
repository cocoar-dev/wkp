import type * as C from './contracts';

/** An answer of the API that is no success. `code` is one of the codes of the contract or `http_<status>`. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly detail: string | null,
    /** Seconds until it makes sense to try again, when the service says so. */
    readonly retryAfter: number | null = null,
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
  throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.detail ?? null, Number(response.headers.get('Retry-After')) || null);
}

let signedInAgain: () => Promise<void> | null = () => null;
/** Sets what a question waits for when nobody is signed in any more. Null when there is nothing to wait for. */
export function whenSignedOut(wait: typeof signedInAgain): void {
  signedInAgain = wait;
}

/** Asks the API. A question that finds nobody signed in was not even looked at, so it can be asked again after that. */
async function ask<T>(...question: Parameters<typeof request>): Promise<T> {
  for (;;) {
    try {
      return await request<T>(...question);
    } catch (error) {
      const again = error instanceof ApiError && error.status === 401 ? signedInAgain() : null;
      if (!again) throw error;
      await again;
    }
  }
}

const get = <T>(path: string, query?: Query, signal?: AbortSignal) => ask<T>('GET', `/api/v1${path}`, { query, signal });
const post = <T>(path: string, body: object = {}) => ask<T>('POST', `/api/v1${path}`, { body });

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
  /** Says at once when nobody is signed in. */
  me: () => request<C.MeAnswer>('GET', '/api/v1/me'),
  reference: () => get<C.ReferenceAnswer>('/reference'),
  places: (q: string, signal?: AbortSignal) => get<C.PlacesAnswer>('/places', { q }, signal),
  weather: (place: PlaceQuestion, from: string, until: string, lang: string) => get<C.WeatherAnswer>('/weather', { ...at(place), from, until, lang }),
  climate: (place: PlaceQuestion, lang: string) => get<C.ClimateAnswer>('/climate', { ...at(place), lang }),
  history: (place: PlaceQuestion, from: string, until: string, lang: string) => get<C.HistoryAnswer>('/history', { ...at(place), from, until, days: true, lang }),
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
};

const step = <T>(path: string, body?: object) => request<T>('POST', `/auth/${path}`, { body });

/** The steps of signing in. They answer with a cookie that no script can read. */
export const auth = {
  options: () => request<C.SignInOptions>('GET', '/auth/options'),
  sendCode: (email: string) => step<null>('code', { email }),
  redeemCode: (email: string, code: string) => step<null>('code/redeem', { email, code }),
  beginPasskey: () => step<C.PasskeyCeremony<PublicKeyCredentialRequestOptionsJSON>>('passkey/begin'),
  redeemPasskey: (ceremonyId: string, credential: AuthenticationResponseJSON) => step<null>('passkey', { ceremonyId, credential }),
  beginNewPasskey: () => step<C.PasskeyCeremony<PublicKeyCredentialCreationOptionsJSON>>('passkeys/begin'),
  addPasskey: (ceremonyId: string, credential: RegistrationResponseJSON) => step<null>('passkeys', { ceremonyId, credential }),
  signOut: () => step<null>('sign-out'),
};

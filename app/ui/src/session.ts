import { reactive } from 'vue';
import { ApiError, api } from './api/client';
import type { MeAnswer, Permission, SourceInfo } from './api/contracts';

interface Session {
  state: 'loading' | 'signed_out' | 'failed' | 'ready';
  error: unknown;
  me: MeAnswer | null;
  sources: SourceInfo[];
}

export const session = reactive<Session>({ state: 'loading', error: null, me: null, sources: [] });

export async function loadSession(): Promise<void> {
  try {
    session.me = await api.me();
    if (may('read')) session.sources = (await api.reference()).sources;
    session.state = 'ready';
  } catch (error) {
    session.error = error;
    session.state = error instanceof ApiError && error.status === 401 ? 'signed_out' : 'failed';
  }
}

/** Permissions that others include are named as well. */
export const may = (permission: Permission): boolean => session.me?.permissions.includes(permission) ?? false;

export const sourceName = (key: string): string => session.sources.find((s) => s.key === key)?.name ?? key;

export function signIn(): void {
  location.assign(`/auth/sign-in?returnUrl=${encodeURIComponent(location.pathname + location.search)}`);
}

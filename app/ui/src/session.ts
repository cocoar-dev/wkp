import { reactive, watch } from 'vue';
import { ApiError, api, auth, whenSignedOut } from './api/client';
import type { MeAnswer, Permission, SourceInfo } from './api/contracts';

interface Session {
  state: 'loading' | 'signed_out' | 'failed' | 'ready';
  error: unknown;
  /** Whether this app has a sign-in page of its own. */
  ownPage: boolean;
  /** Who is or was signed in on this page. */
  me: MeAnswer | null;
  sources: SourceInfo[];
}

export const session = reactive<Session>({ state: 'loading', error: null, ownPage: false, me: null, sources: [] });

export async function loadSession(): Promise<void> {
  try {
    const me = await api.me();
    // Nothing of what one person had open is for another one.
    if (session.me && session.me.id !== me.id) return location.reload();
    [session.me, session.ownPage] = [me, me.passkeys];
    if (may('read')) session.sources = (await api.reference()).sources;
    session.state = 'ready';
  } catch (error) {
    session.error = error;
    const signedOut = error instanceof ApiError && error.status === 401;
    if (signedOut) session.ownPage = await auth.options().then((options) => options.ownPage, () => false);
    session.state = signedOut ? 'signed_out' : 'failed';
  }
}

// What is open stays as it is behind the sign-in page of this app, and goes on after it. The page of a provider would replace it, so that
// is left to the user.
whenSignedOut(() => {
  if (!session.ownPage) return null;
  session.state = 'signed_out';
  return new Promise((resolve) => {
    const stop = watch(() => session.state, (state) => {
      if (state !== 'ready') return;
      stop();
      resolve();
    });
  });
});

/** Permissions that others include are named as well. */
export const may = (permission: Permission): boolean => session.me?.permissions.includes(permission) ?? false;

export const sourceName = (key: string): string => session.sources.find((s) => s.key === key)?.name ?? key;

/** Leads to the page of the identity provider and back here. */
export const providerPage = (): string => `/auth/sign-in?returnUrl=${encodeURIComponent(location.pathname + location.search)}`;

export function signIn(): void {
  if (session.ownPage) session.state = 'signed_out';
  else location.assign(providerPage());
}

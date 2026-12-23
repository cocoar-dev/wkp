import { useToast } from '@cocoar/vue-ui';
import { ApiError } from './api/client';
import { type TextKey, useText } from './i18n';
import { signIn } from './session';

const known: Record<string, TextKey> = {
  unreachable: 'error.unreachable',
  invalid: 'error.invalid',
  not_found: 'error.not_found',
  conflict: 'error.conflict',
  unavailable: 'error.unavailable',
  code_invalid: 'signIn.problem.code_invalid',
  passkey_refused: 'signIn.problem.passkey_refused',
  second_factor: 'signIn.problem.second_factor',
  sign_in_again: 'signIn.problem.sign_in_again',
};

/** Tells the user what happened. */
export function useFeedback() {
  const toast = useToast();
  const { t, counted } = useText();

  function describe(error: unknown): string {
    if (!(error instanceof ApiError)) return t('error.unexpected', { status: String(error) });
    if (error.status === 401) return t('error.signed_out');
    if (error.status === 403) return t('error.forbidden');
    if (error.code === 'rate_limited') return counted('signIn.problem.rate_limited', Math.ceil((error.retryAfter ?? 60) / 60));
    const text = known[error.code];
    if (!text) return t('error.unexpected', { status: error.status });
    // The platform explains in English what exactly it refused.
    return [t(text), error.code === 'invalid' || error.code === 'conflict' ? error.detail : null].filter(Boolean).join(' ');
  }

  return {
    describe,
    done: (title: string, text: string) => void toast.success(text, { title }),
    fail(error: unknown) {
      const signedOut = error instanceof ApiError && error.status === 401;
      toast.error(describe(error), {
        title: t('error.title'),
        action: signedOut ? { label: t('signIn.action'), callback: signIn } : undefined,
      });
    },
  };
}

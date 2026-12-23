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
};

/** Tells the user what happened. */
export function useFeedback() {
  const toast = useToast();
  const { t } = useText();

  function describe(error: unknown): string {
    if (!(error instanceof ApiError)) return t('error.unexpected', { status: String(error) });
    if (error.status === 401) return t('error.signed_out');
    if (error.status === 403) return t('error.forbidden');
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

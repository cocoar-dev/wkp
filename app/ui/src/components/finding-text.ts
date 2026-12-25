import type { Finding } from '../api/contracts';
import { type TextKey, useText } from '../i18n';
import { MONTH_FIELDS } from '../domain/values';

const FIELDS = [...MONTH_FIELDS, 'snowDepth'] as const;
const KNOWN = ['empty', 'invalid_point', 'invalid_value', 'fewer_values', 'changed_values', 'fewer_points', 'not_newer', 'invalid_issue'];

/** What the check of a delivery found, in words. */
export function useFindingText() {
  const { t, number } = useText();
  return ({ code, count, detail }: Finding): string => {
    if (!KNOWN.includes(code)) return detail ?? code;
    const text = t(`finding.${code}` as TextKey, { count: number(count) });
    const field = FIELDS.find((name) => detail?.startsWith(`${name}:`));
    return field ? t('finding.field', { value: t(`value.${field}`), text }) : text;
  };
}

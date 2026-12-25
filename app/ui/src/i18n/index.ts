import { createCoarLocalization, IntlLocaleDataSource, useLocalization } from '@cocoar/vue-localization';
import { computed } from 'vue';
import type { Condition, Field, KnownValue } from '../api/contracts';
import { type Kind, kindOf, toShown } from '../domain/values';
import { de } from './de';
import { en } from './en';

export type Language = 'de' | 'en';

type Leaves<T, P extends string = ''> = { [K in keyof T & string]: T[K] extends string ? `${P}${K}` : Leaves<T[K], `${P}${K}.`> }[keyof T & string];
export type TextKey = Leaves<typeof de>;
type CountKey = TextKey extends infer K ? (K extends `${infer Base}.other` ? Base : never) : never;
type Params = Record<string, string | number>;

const STORED = 'wkp.language';

/** Plain English would write the month before the day, and times with AM and PM. */
const localeOf = (language: string) => (language === 'en' ? 'en-GB' : language);

function preferred(): Language {
  const stored = localStorage.getItem(STORED);
  if (stored === 'de' || stored === 'en') return stored;
  return navigator.languages.find((l) => /^(de|en)\b/.test(l))?.startsWith('de') ? 'de' : 'en';
}

export function createLocalization() {
  const language = preferred();
  document.documentElement.lang = language;
  const plugin = createCoarLocalization({ defaultLanguage: language });
  // The components of the design system write dates themselves, such as a date field.
  const formats = new IntlLocaleDataSource();
  plugin.service.addLocaleDataSource({ load: (language) => formats.load(localeOf(language)) });
  plugin.service.i18nStore.setTranslations('de', de);
  plugin.service.i18nStore.setTranslations('en', en);
  return plugin;
}

/** Texts and formats in the language of the user. */
export function useText() {
  const service = useLocalization()!;
  const language = computed(() => service.language.value as Language);
  const format = (options: Intl.DateTimeFormatOptions) => computed(() => new Intl.DateTimeFormat(localeOf(language.value), options));
  // A date without a time belongs to no time zone.
  const dayFormat = format({ day: 'numeric', month: 'long', timeZone: 'UTC' });
  const weekdayFormat = format({ weekday: 'short', timeZone: 'UTC' });
  const shortFormat = format({ day: 'numeric', month: 'numeric', timeZone: 'UTC' });
  const monthFormat = format({ month: 'long', timeZone: 'UTC' });
  const monthShortFormat = format({ month: 'short', timeZone: 'UTC' });
  const momentFormat = format({ day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' });
  const yearFormat = format({ day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' });
  const plural = computed(() => new Intl.PluralRules(language.value));

  const t = (key: TextKey, params?: Params): string => service.t(key, params);
  const at = (date: string) => new Date(`${date}T00:00:00Z`);
  const number = (value: number, digits = 0): string => {
    const text = new Intl.NumberFormat(language.value, { minimumFractionDigits: digits, maximumFractionDigits: digits, signDisplay: 'negative' }).format(value);
    return text.replace('-', '−');
  };
  /** A value of the API as people read it. Degrees have no letter, there is no other scale here. */
  const amount = (kind: Kind, value: number, digits = kind.digits): string => `${number(toShown(kind, value), digits)}${kind.unit === '°C' ? '°' : `\u00a0${kind.unit}`}`;
  const day = (date: string) => dayFormat.value.format(at(date));

  return {
    language,
    t,
    /** A text for a name the platform chose. Shows the name itself, or what is given, when this version does not know it. */
    named: (group: string, name: string, otherwise = name, params?: Params): string => service.t(`${group}.${name}`, params, otherwise),
    counted: (key: CountKey, count: number, params?: Params): string => t(`${key}.${plural.value.select(count) === 'one' ? 'one' : 'other'}` as TextKey, { count: number(count), ...params }),
    number,
    amount,
    /** The word for the weather, or the number with its unit. */
    known(field: Field, ofDay: boolean, value: KnownValue | undefined): string {
      if (value?.condition) return t(`condition.${value.condition satisfies Condition}`);
      const kind = kindOf(field, ofDay);
      return kind && value?.value !== undefined ? amount(kind, value.value) : t('value.unknown');
    },
    day,
    weekday: (date: string) => weekdayFormat.value.format(at(date)),
    shortDay: (date: string) => shortFormat.value.format(at(date)),
    month: (month: number) => monthFormat.value.format(Date.UTC(2026, month - 1, 1)),
    monthShort: (month: number) => monthShortFormat.value.format(Date.UTC(2026, month - 1, 1)),
    span: (from: string, until: string) => (from === until ? day(from) : t('span', { from: day(from), until: day(until) })),
    moment: (time: string) => momentFormat.value.format(new Date(time)),
    /** A date with its year. */
    fullDay: (date: string) => yearFormat.value.format(at(date)),
    async setLanguage(next: Language) {
      localStorage.setItem(STORED, next);
      document.documentElement.lang = next;
      await service.setLanguage(next);
    },
  };
}

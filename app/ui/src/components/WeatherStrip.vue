<script setup lang="ts">
import { CoarButton, CoarIcon } from '@cocoar/vue-ui';
import { computed } from 'vue';
import type { DayField, ForecastDay, MonthField, WeatherAnswer } from '../api/contracts';
import { yearsOf } from '../domain/origins';
import { DAILY, MONTHLY, MONTH_FIELDS } from '../domain/values';
import { useText } from '../i18n';
import { conditionSign } from '../icons';
import { may } from '../session';

/** The period on one scale of temperatures: every day of the forecast has a bar of its own, the typical weather is one wide wash. */
const props = defineProps<{ answer: WeatherAnswer; today: string }>();
const emit = defineEmits<{ day: [day: ForecastDay]; enter: [] }>();
const { t, amount, day, weekday, shortDay, span } = useText();

const days = computed(() => props.answer.forecast?.days ?? []);
const typical = computed(() => props.answer.typical);
const years = computed(() => yearsOf(typical.value?.origins ?? {}));
const scale = computed(() => {
  const all = [...days.value, typical.value?.values].flatMap((d) => [d?.temperatureMax, d?.temperatureMin]).filter((v) => v !== undefined);
  const [low, high] = [Math.min(...all), Math.max(...all)];
  const room = Math.max(8, high - low);
  return { low: (low + high - room) / 2, room };
});
const at = (value: number) => ((value - scale.value.low) / scale.value.room) * 100;
const bar = ({ temperatureMax: max, temperatureMin: min }: { temperatureMax?: number; temperatureMin?: number }) =>
  max === undefined || min === undefined ? null : { bottom: `${at(min)}%`, height: `${Math.max(2, at(max) - at(min))}%` };
const isKnown = computed(() => MONTH_FIELDS.some((field) => typical.value?.values[field] !== undefined));
const mark = computed(() => new Set(props.answer.forecast?.entries.map((e) => `${e.date} ${e.field}`)));
const byHand = (d: ForecastDay, field: DayField) => mark.value.has(`${d.date} ${field}`);
/** Nothing for a day without rain, but 0 mm where the probability makes one ask for the amount. */
const rain = (d: ForecastDay) => {
  if (d.rainAmount === undefined) return '–';
  const asks = d.rainAmount > 0 || (d.rainProbability ?? 1) >= 0.1 || byHand(d, 'rainAmount');
  return asks ? amount(DAILY.rainAmount, d.rainAmount, d.rainAmount ? undefined : 0) : '';
};
/** Without a word about the amount on any day the line is left out. */
const wet = computed(() => days.value.some(rain));
const usual = (field: MonthField) => (typical.value?.values[field] === undefined ? t('value.unknown') : amount(MONTHLY[field], typical.value.values[field]!));
const facts = [
  { field: 'temperatureMax', text: 'strip.day', temperature: true },
  { field: 'temperatureMin', text: 'strip.night', temperature: true },
  { field: 'rainDayShare', text: 'value.rainDayShare' },
  { field: 'rainAmount', text: 'strip.rainMonth' },
  { field: 'sunshineHours', text: 'strip.sun' },
] as const;
</script>

<template>
  <div class="strip" :class="{ mixed: days.length && typical }" :style="{ '--share': `${Math.max(1, days.length * 0.32)}fr` }">
    <section v-if="days.length" :aria-label="t('strip.forecast')">
      <header>
        <h2>{{ t('strip.forecast') }}</h2>
        <p class="muted small">{{ t('strip.eachDay', { span: span(days[0]!.date, days.at(-1)!.date) }) }}</p>
      </header>
      <div>
      <ol class="days">
        <li v-for="d in days" :key="d.date">
          <button type="button" class="plain day" :aria-label="t('strip.open', { day: day(d.date) })" :aria-describedby="`day-${d.date}`" @click="emit('day', d)">
            <span class="when"><strong>{{ d.date === today ? t('strip.today') : weekday(d.date) }}</strong><span class="muted num">{{ shortDay(d.date) }}</span></span>
            <span :id="`day-${d.date}`" class="values">
              <CoarIcon :name="conditionSign(d.condition)" size="l" role="img" :class="{ faint: !d.condition, hand: byHand(d, 'condition') }" :aria-label="d.condition ? t(`condition.${d.condition}`) : t('strip.noCondition')" />
              <span class="plot">
                <i v-if="bar(d)" class="solid" :style="bar(d)!">
                  <b class="num" :class="{ hand: byHand(d, 'temperatureMax') }">{{ amount(DAILY.temperatureMax, d.temperatureMax!, 0) }}</b>
                  <em class="num" :class="{ hand: byHand(d, 'temperatureMin') }">{{ amount(DAILY.temperatureMin, d.temperatureMin!, 0) }}</em>
                </i>
                <template v-else>
                  <!-- Late in the day only one of the two may still lie ahead. -->
                  <b v-if="d.temperatureMax !== undefined" class="num" :style="{ bottom: `${at(d.temperatureMax)}%` }" :class="{ hand: byHand(d, 'temperatureMax') }">{{ amount(DAILY.temperatureMax, d.temperatureMax, 0) }}</b>
                  <em v-if="d.temperatureMin !== undefined" class="num" :style="{ top: `${100 - at(d.temperatureMin)}%` }" :class="{ hand: byHand(d, 'temperatureMin') }">{{ amount(DAILY.temperatureMin, d.temperatureMin, 0) }}</em>
                  <span v-if="d.temperatureMax === undefined && d.temperatureMin === undefined" class="faint middle">–</span>
                </template>
              </span>
              <span class="line num" :class="{ faint: !d.rainProbability, hand: byHand(d, 'rainProbability') }">
                <CoarIcon name="droplet" size="xs" /><span>{{ d.rainProbability === undefined ? '–' : amount(DAILY.rainProbability, d.rainProbability) }}</span>
              </span>
              <span v-if="wet" class="line amount num" :class="{ hand: byHand(d, 'rainAmount') }">{{ rain(d) || '\u00a0' }}</span>
              <span class="line num" :class="{ hand: byHand(d, 'gustMax') }">
                <CoarIcon :name="byHand(d, 'gustMax') ? 'pencil' : 'wind'" size="xs" /><span>{{ d.gustMax === undefined ? '–' : Math.round(d.gustMax * DAILY.gustMax.factor) }}</span>
              </span>
              <span v-if="answer.forecast!.entries.some((e) => e.date === d.date)" class="visually-hidden">{{ t('strip.byHand') }}</span>
            </span>
          </button>
        </li>
      </ol>
      <p class="muted small key">{{ t('strip.key') }}</p>
      </div>
    </section>

    <section v-if="typical" class="typical" :aria-label="t('strip.typical')">
      <header>
      <h2>{{ t('strip.typical') }}</h2>
      <p class="muted small">{{ years ? t('strip.mean', { span: span(typical.from, typical.until), ...years }) : span(typical.from, typical.until) }}</p>
      </header>
      <div v-if="isKnown">
        <div v-if="days.length" class="wash-row" aria-hidden="true">
          <span class="plot">
            <i v-if="bar(typical.values)" class="wash" :style="bar(typical.values)!"><b class="num">{{ usual('temperatureMax') }}</b><em class="num">{{ usual('temperatureMin') }}</em></i>
          </span>
        </div>
        <dl class="num">
          <div v-for="fact in facts" :key="fact.field" :class="{ temperature: 'temperature' in fact && bar(typical.values) }"><dt>{{ t(fact.text) }}</dt><dd>{{ usual(fact.field) }}</dd></div>
        </dl>
        <p class="words">{{ typical.values.text }} <span class="muted">{{ t('strip.single') }}</span></p>
      </div>
      <div v-else class="nothing">
        <p><strong>{{ t('strip.nothing.title') }}</strong> {{ t('strip.nothing.text') }}</p>
        <CoarButton v-if="may('edit')" size="s" variant="secondary" icon-start="pencil" @click="emit('enter')">{{ t('strip.nothing.action') }}</CoarButton>
      </div>
    </section>
    <section v-if="!typical && !days.length"><p class="muted">{{ t('strip.empty') }}</p></section>
  </div>
</template>

<style scoped>
.strip { display: grid; overflow: hidden; border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
.mixed { grid-template: auto 1fr / minmax(0, var(--share)) minmax(270px, 1fr); }
/* Both parts have one scale, so both begin at the same height. */
.mixed > section { display: grid; grid-row: span 2; grid-template-rows: subgrid; align-content: start; }
section { min-width: 0; padding: var(--coar-spacing-l); }
.typical { background: var(--typical); }
/* Positioned, so that hidden texts scroll along and do not widen the page. */
.days { position: relative; display: grid; grid-auto-flow: column; grid-auto-columns: minmax(58px, 1fr); margin: 14px -8px 0; overflow-x: auto; }
.day { display: grid; justify-items: center; gap: 4px; width: 100%; padding: 8px 2px; border-radius: var(--coar-card-radius); }
.day:hover { background: var(--canvas); }
.day:focus-visible { outline-offset: -2px; }
.values { display: grid; justify-items: center; gap: 4px; width: 100%; }
.when { display: grid; justify-items: center; line-height: 1.25; }
.when .muted { font-size: 13px; }
.plot { position: relative; display: block; width: 100%; height: 132px; margin: 30px 0 28px; }
.plot i { position: absolute; font-style: normal; }
.plot b, .plot em { position: absolute; left: 50%; font-style: normal; white-space: nowrap; transform: translateX(-50%); }
.plot b { bottom: 100%; padding-bottom: 3px; font-size: 18px; font-weight: 650; }
.plot em { top: 100%; padding-top: 2px; color: var(--coar-text-neutral-secondary); }
.middle { position: absolute; top: 50%; left: 50%; }
.solid { left: calc(50% - 6px); width: 12px; border-radius: var(--coar-radius-xs); background: var(--wx-warm); }
.wash { right: 0; left: 0; border-radius: var(--coar-card-radius); background: var(--wx-warm-wash); }
.wash-row { padding-top: 90px; }
.line { display: inline-flex; align-items: center; gap: 4px; font-size: 15px; white-space: nowrap; }
.amount { min-height: 20px; margin-top: -5px; color: var(--coar-text-neutral-secondary); font-size: 13px; }
.faint { color: var(--coar-text-neutral-tertiary); }
.values .hand, .plot .hand { color: var(--coar-text-accent-primary); font-weight: 650; }
.key { margin-top: 10px; }
dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(104px, 1fr)); gap: 12px 20px; margin: 6px 0 14px; }
.strip:not(.mixed) dl { margin-top: 20px; }
dt { color: var(--coar-text-neutral-secondary); font-size: 14px; }
dd { font-size: 18px; font-weight: 650; }
.strip:not(.mixed) dd { font-size: 26px; font-weight: 600; }
.mixed .temperature { display: none; }
.words { max-width: 60ch; }
.nothing { display: grid; justify-items: start; gap: 12px; margin-top: 16px; }
.nothing p { max-width: 46ch; }
@container page (max-width: 900px) { .mixed { grid-template: none; } .mixed > section { display: block; } .wash-row { display: none; } .mixed .temperature { display: block; } }
@container page (max-width: 720px) { section { padding: var(--coar-spacing-m); } }
</style>

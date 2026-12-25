<script setup lang="ts">
import { computed } from 'vue';
import type { HistoryAnswer, HistoryYear } from '../api/contracts';
import { MONTHLY } from '../domain/values';
import { useText } from '../i18n';

/** Year by year on one scale: the thin line reaches from the coldest night to the warmest day, the bar from the mean night to the mean day. */
const props = defineProps<{ answer: HistoryAnswer; label: string }>();
const emit = defineEmits<{ open: [year: HistoryYear] }>();
const { t, number, amount } = useText();

/** On a single day the mean and the extremes are the same. */
const single = computed(() => props.answer.from === props.answer.until);
const snow = computed(() => !!props.answer.origins.snowDepth);
const lines = computed(() => [...(props.answer.runningYear ? [props.answer.runningYear] : []), ...props.answer.years.toReversed()]);
const isMeasured = (y: HistoryYear) => !!y.warmest || !!y.coldest || y.rainAmount !== undefined || !!y.wettest || y.snowDepth !== undefined;

const scale = computed(() => {
  const all = lines.value.flatMap((y) => [y.warmest?.value, y.coldest?.value]).filter((v) => v !== undefined);
  const low = Math.floor(Math.min(0, ...all));
  return { low, room: Math.ceil(Math.max(10, ...all)) - low };
});
const at = (value: number) => ((value - scale.value.low) / scale.value.room) * 100;
const between = (from: number, until: number) => ({ left: `${at(from)}%`, width: `${Math.max(0, at(until) - at(from))}%` });
const wettest = computed(() => Math.max(1, ...lines.value.map((y) => y.rainAmount ?? 0)));
const rainBar = (value: number) => ({ width: `${(value / wettest.value) * 100}%` });
const most = computed(() => Math.max(...props.answer.years.map((y) => y.temperatureMax ?? -Infinity)));

const degrees = (value: number | undefined) => (value === undefined ? '–' : amount(MONTHLY.temperatureMax, value));
const rain = (value: number | undefined) => (value === undefined ? '–' : `${number(value, single.value ? 1 : 0)}\u00a0mm`);
</script>

<template>
  <div class="table" :class="{ snow, single }" role="table" :aria-label="label">
    <div class="line head" role="row">
      <span role="columnheader">{{ t('history.year') }}</span>
      <span role="columnheader">{{ t('year.range') }}</span>
      <span v-if="!single" class="hot" role="columnheader">{{ t('history.warmestShort') }}</span>
      <span class="rain-head" role="columnheader">{{ t('year.rainShort') }}</span>
      <span v-if="!single" class="wet" role="columnheader">{{ t('history.rainDays') }}</span>
      <span v-if="snow" class="deep" role="columnheader">{{ t('history.snow') }}</span>
    </div>
    <div v-for="y in lines" :key="y.year" class="line" :class="{ running: y === answer.runningYear }" role="row">
      <span role="rowheader">
        <button v-if="isMeasured(y)" type="button" class="plain year" :aria-label="t('history.open', { year: y.year })" @click="emit('open', y)">{{ y.year }}</button>
        <span v-else class="muted">{{ y.year }}</span>
      </span>
      <span class="range num" role="cell">
        <span class="low">{{ degrees(y.temperatureMin) }}</span>
        <span class="track">
          <i v-if="y.warmest && y.coldest && !single" class="reach" :style="between(y.coldest.value, y.warmest.value)" />
          <i v-if="y.temperatureMax !== undefined && y.temperatureMin !== undefined" class="warm" :style="between(y.temperatureMin, y.temperatureMax)" />
        </span>
        <span :class="{ top: y !== answer.runningYear && y.temperatureMax === most }">{{ degrees(y.temperatureMax) }}</span>
      </span>
      <span v-if="!single" class="hot num" :class="{ top: y.warmest && y.warmest.date === answer.extremes.warmest?.date }" role="cell">{{ degrees(y.warmest?.value) }}</span>
      <span class="amount num" role="cell"><span class="track"><i v-if="y.rainAmount" class="rain" :style="rainBar(y.rainAmount)" /></span><span>{{ rain(y.rainAmount) }}</span></span>
      <span v-if="!single" class="wet num" role="cell">{{ y.rainDays ?? '–' }}</span>
      <span v-if="snow" class="deep num" :class="{ muted: y.snowDepth === undefined }" role="cell">{{ y.snowDepth === undefined ? '–' : `${number(y.snowDepth)}\u00a0cm` }}</span>
    </div>
    <div class="line mean" role="row">
      <span role="rowheader"><span class="wide">{{ t('history.average') }}</span><span class="tight" aria-hidden="true">Ø</span></span>
      <span class="range num" role="cell">
        <span class="low">{{ degrees(answer.average.temperatureMin) }}</span>
        <span class="track"><i v-if="answer.average.temperatureMax !== undefined && answer.average.temperatureMin !== undefined" class="wash" :style="between(answer.average.temperatureMin, answer.average.temperatureMax)" /></span>
        <span>{{ degrees(answer.average.temperatureMax) }}</span>
      </span>
      <span v-if="!single" class="hot" role="cell" />
      <span class="amount num" role="cell"><span class="track"><i v-if="answer.average.rainAmount" class="rain faint" :style="rainBar(answer.average.rainAmount)" /></span><span>{{ rain(answer.average.rainAmount) }}</span></span>
      <span v-if="!single" class="wet num" role="cell">{{ answer.average.rainDays === undefined ? '–' : number(answer.average.rainDays) }}</span>
      <span v-if="snow" class="deep" role="cell" />
    </div>
  </div>
</template>

<style scoped>
.line { display: grid; grid-template-columns: 104px minmax(0, 1.7fr) 74px minmax(0, 1fr) 76px; align-items: center; gap: 0 24px; min-height: 40px; margin: 0 -12px; padding: 0 12px; border-top: 1px solid var(--coar-border-neutral-tertiary); }
.snow .line { grid-template-columns: 104px minmax(0, 1.7fr) 74px minmax(0, 1fr) 76px 58px; }
.single .line { grid-template-columns: 104px minmax(0, 1.7fr) minmax(0, 1fr); }
.single.snow .line { grid-template-columns: 104px minmax(0, 1.7fr) minmax(0, 1fr) 58px; }
.head { min-height: 32px; border: 0; color: var(--coar-text-neutral-secondary); font-size: 14px; }
.hot, .wet, .deep { text-align: right; }
.year { min-height: 34px; margin: 0 -6px; padding: 0 6px; font-weight: 550; text-decoration: underline; text-decoration-color: var(--coar-border-neutral-secondary); text-underline-offset: 4px; }
.year:hover { border-radius: var(--coar-button-radius); background: var(--coar-background-neutral-tertiary); }
.running + .line { border-top-width: 2px; }
.mean { border-radius: 0 0 var(--coar-card-radius) var(--coar-card-radius); background: var(--typical); font-weight: 600; }
.range { display: grid; grid-template-columns: 50px minmax(0, 1fr) 50px; align-items: center; gap: 10px; }
.low { color: var(--coar-text-neutral-secondary); text-align: right; }
.amount { display: grid; grid-template-columns: minmax(0, 1fr) 64px; align-items: center; gap: 10px; }
.amount > :last-child { text-align: right; }
.track { position: relative; display: block; height: 10px; }
.track i { position: absolute; top: 0; left: 0; min-width: 2px; height: 10px; }
.warm, .wash { border-radius: 5px; background: var(--wx-warm); }
.wash { background: var(--wx-warm-wash); }
.track .reach { top: 4px; height: 2px; background: var(--wx-warm); opacity: 0.6; }
.rain { border-radius: 0 4px 4px 0; background: var(--wx-rain); }
.faint { opacity: 0.45; }
.top { font-weight: 750; }
.tight { display: none; }
@container page (max-width: 720px) {
  .table .line { grid-template-columns: 40px minmax(0, 1fr) 54px; gap: 0 8px; font-size: 15px; }
  .table.snow .line { grid-template-columns: 40px minmax(0, 1fr) 54px 46px; }
  .hot, .wet { display: none; }
  .range { grid-template-columns: 42px minmax(0, 1fr) 42px; gap: 6px; }
  .amount { grid-template-columns: auto; justify-content: end; }
  .amount .track { display: none; }
  .rain-head { text-align: right; }
  .wide { display: none; }
  .tight { display: inline; }
  .year { min-height: 38px; }
}
</style>

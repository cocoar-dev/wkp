<script setup lang="ts">
import { CoarIcon } from '@cocoar/vue-ui';
import { computed } from 'vue';
import type { ClimateAnswer, MonthField } from '../api/contracts';
import { MONTHLY } from '../domain/values';
import { useText } from '../i18n';
import { may } from '../session';

/** Twelve months as a table that shows its numbers as bars. One scale for each kind of value. */
const props = defineProps<{ climate: ClimateAnswer; meant: number[] }>();
const emit = defineEmits<{ open: [month: number, field: MonthField] }>();
const { t, amount, month, monthShort } = useText();

const scale = computed(() => {
  const all = props.climate.months.flatMap(({ values }) => [values.temperatureMax, values.temperatureMin]).filter((v) => v !== undefined);
  const low = Math.floor(Math.min(0, ...all));
  return { low, room: Math.ceil(Math.max(20, ...all)) - low };
});
const at = (value: number) => ((value - scale.value.low) / scale.value.room) * 100;
const share = (value: number, all: number) => ({ width: `${Math.min(100, (value / all) * 100)}%` });
const mark = computed(() => new Set(props.climate.entries.map((e) => `${e.month} ${e.field}`)));

interface Cell {
  field: MonthField;
  text: string;
  hand: boolean;
}
const rows = computed(() =>
  props.climate.months.map(({ month: number, values }) => {
    const cell = (field: MonthField): Cell => ({ field, text: values[field] === undefined ? '–' : amount(MONTHLY[field], values[field]!), hand: mark.value.has(`${number} ${field}`) });
    const max = cell('temperatureMax');
    if (values.temperatureMax === undefined && may('edit')) max.text = t('year.enter');
    return { number, values, max, min: cell('temperatureMin'), days: cell('rainDayShare'), rain: cell('rainAmount'), sun: cell('sunshineHours') };
  }),
);
const label = (number: number, { field, text, hand }: Cell) => `${t('year.cell', { value: t(`value.${field}`), month: month(number) })}: ${text}${hand ? `, ${t('strip.byHand')}` : ''}`;
</script>

<template>
  <div class="year" role="table" :aria-label="t('year.label')">
    <div class="line head" role="row">
      <span role="columnheader">{{ t('year.month') }}</span>
      <span role="columnheader">{{ t('year.range') }}</span>
      <span role="columnheader"><span class="wide">{{ t('year.rain') }}</span><span class="tight">{{ t('year.rainShort') }}</span></span>
      <span role="columnheader"><span class="wide">{{ t('year.sun') }}</span><span class="tight">{{ t('year.sunShort') }}</span></span>
    </div>
    <div v-for="row in rows" :key="row.number" class="line" :class="{ meant: meant.includes(row.number) }" role="row">
      <span class="month" role="rowheader"><span class="wide">{{ month(row.number) }}</span><span class="tight">{{ monthShort(row.number) }}</span></span>
      <span class="range num" role="cell">
        <button type="button" class="plain cell low" :class="{ hand: row.min.hand }" :aria-label="label(row.number, row.min)" @click="emit('open', row.number, 'temperatureMin')">{{ row.min.text }}</button>
        <span class="track"><i v-if="row.values.temperatureMax !== undefined && row.values.temperatureMin !== undefined" class="warm" :style="{ left: `${at(row.values.temperatureMin)}%`, width: `${at(row.values.temperatureMax) - at(row.values.temperatureMin)}%` }" /></span>
        <button type="button" class="plain cell" :class="{ hand: row.max.hand }" :aria-label="label(row.number, row.max)" @click="emit('open', row.number, 'temperatureMax')"><CoarIcon v-if="row.max.hand" name="pencil" size="xs" />{{ row.max.text }}</button>
      </span>
      <span class="amount num" role="cell">
        <span class="track"><i v-if="row.values.rainDayShare !== undefined" class="rain" :style="share(row.values.rainDayShare, 1)" /></span>
        <button type="button" class="plain cell" :class="{ hand: row.days.hand }" :aria-label="label(row.number, row.days)" @click="emit('open', row.number, 'rainDayShare')"><CoarIcon v-if="row.days.hand" name="pencil" size="xs" />{{ row.days.text }}</button>
        <button type="button" class="plain cell mm" :class="{ hand: row.rain.hand }" :aria-label="label(row.number, row.rain)" @click="emit('open', row.number, 'rainAmount')">{{ row.rain.text }}</button>
      </span>
      <span class="amount sunny num" role="cell">
        <span class="track"><i v-if="row.values.sunshineHours !== undefined" class="sun" :style="share(row.values.sunshineHours, 14)" /></span>
        <button type="button" class="plain cell" :class="{ hand: row.sun.hand }" :aria-label="label(row.number, row.sun)" @click="emit('open', row.number, 'sunshineHours')"><CoarIcon v-if="row.sun.hand" name="pencil" size="xs" />{{ row.sun.text }}</button>
      </span>
    </div>
  </div>
</template>

<style scoped>
.line { display: grid; grid-template-columns: 104px minmax(0, 1.5fr) minmax(0, 1.1fr) minmax(0, 0.9fr); gap: 0 28px; align-items: center; min-height: 38px; margin: 0 -12px; padding: 0 12px; border-top: 1px solid var(--coar-border-neutral-tertiary); }
.head { min-height: 32px; border: 0; color: var(--coar-text-neutral-secondary); font-size: 14px; }
.meant { background: var(--typical); }
.meant .month { font-weight: 650; }
.range, .amount { display: grid; align-items: center; gap: 10px; }
.range { grid-template-columns: 50px minmax(0, 1fr) minmax(56px, auto); }
.amount { grid-template-columns: minmax(0, 1fr) minmax(48px, auto) 68px; }
.sunny { grid-template-columns: minmax(0, 1fr) minmax(62px, auto); }
.track { position: relative; display: block; height: 10px; }
.track i { position: absolute; top: 0; left: 0; min-width: 2px; height: 10px; }
.warm { border-radius: var(--coar-radius-xs); background: var(--wx-warm); }
.rain { border-radius: 0 var(--coar-radius-xs) var(--coar-radius-xs) 0; background: var(--wx-rain); }
.sun { border-radius: 0 var(--coar-radius-xs) var(--coar-radius-xs) 0; background: var(--wx-sun); }
.cell { display: inline-flex; align-items: center; gap: 4px; min-height: 30px; margin: 0 -4px; padding: 0 4px; border-radius: var(--coar-button-radius); white-space: nowrap; }
.cell:hover { background: var(--coar-background-neutral-tertiary); }
.low { justify-content: flex-end; color: var(--coar-text-neutral-secondary); }
.mm { color: var(--coar-text-neutral-secondary); font-size: 14px; }
.cell.hand { color: var(--coar-text-accent-primary); font-weight: 650; }
.tight { display: none; }
@container page (max-width: 900px) { .line { grid-template-columns: 90px minmax(0, 1.3fr) minmax(0, 1fr) minmax(0, 0.7fr); gap: 0 18px; } .mm { display: none; } .amount { grid-template-columns: minmax(0, 1fr) auto; } }
@container page (max-width: 720px) {
  .line { grid-template-columns: 38px minmax(0, 1fr) 52px 52px; gap: 0 8px; font-size: 15px; }
  .wide { display: none; }
  .tight { display: inline; }
  .head { font-size: 13px; }
  .head > :first-child { visibility: hidden; }
  .head > :nth-child(n + 3) { text-align: right; }
  .range { grid-template-columns: 46px minmax(0, 1fr) minmax(46px, auto); gap: 6px; }
  .amount { grid-template-columns: auto; justify-content: end; }
  .amount .track { display: none; }
  .cell { min-height: 38px; }
}
</style>

<script setup lang="ts">
import { computed } from 'vue';
import type { HistoryYear } from '../api/contracts';
import { DAILY } from '../domain/values';
import { useText } from '../i18n';

/** The single days of one year. */
const props = defineProps<{ close: () => void; year: HistoryYear }>();
const { t, amount, number, day } = useText();
const days = computed(() => props.year.days ?? []);
const snow = computed(() => days.value.some((d) => d.snowDepth !== undefined));
const degrees = (value: number | undefined) => (value === undefined ? '–' : amount(DAILY.temperatureMax, value));
</script>

<template>
  <div class="days">
    <table class="num">
      <thead><tr><th>{{ t('history.day') }}</th><th>{{ t('strip.day') }}</th><th>{{ t('strip.night') }}</th><th>{{ t('year.rainShort') }}</th><th v-if="snow">{{ t('history.snow') }}</th></tr></thead>
      <tbody>
        <tr v-for="d in days" :key="d.date">
          <th>{{ day(d.date) }}</th>
          <td :class="{ top: d.date === year.warmest?.date }">{{ degrees(d.temperatureMax) }}</td>
          <td :class="{ top: d.date === year.coldest?.date }">{{ degrees(d.temperatureMin) }}</td>
          <td :class="{ top: d.date === year.wettest?.date }">{{ d.rainAmount === undefined ? '–' : amount(DAILY.rainAmount, d.rainAmount) }}</td>
          <td v-if="snow">{{ d.snowDepth === undefined ? '–' : `${number(d.snowDepth)}\u00a0cm` }}</td>
        </tr>
      </tbody>
    </table>
    <p class="muted small">{{ t('history.dash') }}</p>
  </div>
</template>

<style scoped>
.days { min-width: min(460px, 100%); font: 15px/1.4 var(--coar-body-base-family); }
table { width: 100%; border-collapse: collapse; }
th, td { padding: 7px 0 7px 12px; font-weight: 400; text-align: right; white-space: nowrap; }
th:first-child { padding-left: 0; text-align: left; }
thead th { color: var(--coar-text-neutral-secondary); font-size: 14px; }
tbody tr { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.top { font-weight: 700; }
p { margin-top: 12px; }
</style>

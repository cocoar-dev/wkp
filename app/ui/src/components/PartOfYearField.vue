<script setup lang="ts">
import { CoarSegmentedControl, CoarSelect } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { type PartOfYear, lengthOf, monthOf, read, wholeMonth, write } from '../domain/part-of-year';
import { useText } from '../i18n';

/** A whole month, or a first and a last day without a year. */
const part = defineModel<PartOfYear>({ required: true });
const { t, month: nameOf } = useText();

const mode = ref<'month' | 'days'>('month');
// Days that happen to be a month stay days for whoever chose them one by one.
watch(part, (next) => { if (!monthOf(next)) mode.value = 'days'; }, { immediate: true });
function setMode(next: string | number | null): void {
  mode.value = next === 'days' ? 'days' : 'month';
  if (mode.value === 'month' && !monthOf(part.value)) part.value = wholeMonth(read(part.value.from).month);
}

const months = computed(() => Array.from({ length: 12 }, (_, i) => ({ value: i + 1, label: nameOf(i + 1) })));
const daysOf = (month: number) => Array.from({ length: lengthOf(month) }, (_, i) => ({ value: i + 1, label: t('history.dayOfMonth', { day: i + 1 }) }));
const ends = computed(() => (['from', 'until'] as const).map((end) => ({ end, label: t(end === 'from' ? 'look.first' : 'look.last'), word: t(`history.${end}`), ...read(part.value[end]) })));
const set = (end: 'from' | 'until', month: number, day: number) => (part.value = { ...part.value, [end]: write(month, Math.min(day, lengthOf(month))) });
</script>

<template>
  <div class="part">
    <CoarSegmentedControl :model-value="mode" size="s" :aria-label="t('history.part')" :options="[{ value: 'month', label: t('history.month') }, { value: 'days', label: t('history.days') }]" @update:model-value="setMode" />
    <CoarSelect v-if="mode === 'month'" :model-value="read(part.from).month" :options="months" size="l" :aria-label="t('search.month')" @update:model-value="part = wholeMonth(Number($event))" />
    <div v-else class="ends">
      <div v-for="e in ends" :key="e.end" class="end" role="group" :aria-label="e.label">
        <span class="muted">{{ e.word }}</span>
        <CoarSelect :model-value="e.day" :options="daysOf(e.month)" size="l" :aria-label="t('history.dayOf', { end: e.label })" @update:model-value="set(e.end, e.month, Number($event))" />
        <CoarSelect :model-value="e.month" :options="months" size="l" :aria-label="t('history.monthOf', { end: e.label })" @update:model-value="set(e.end, Number($event), e.day)" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.part { display: grid; justify-items: start; gap: 8px; }
.part > :last-child { width: 100%; }
.ends { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--coar-spacing-m); }
.end { display: grid; grid-template-columns: 30px 84px minmax(0, 1fr); align-items: center; gap: 6px; }
@container page (max-width: 720px) { .ends { grid-template-columns: minmax(0, 1fr); gap: 8px; } }
</style>

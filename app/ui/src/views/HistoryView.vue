<script setup lang="ts">
import { CoarButton, CoarNotice, CoarSpinner, CoarTag, useDialog } from '@cocoar/vue-ui';
import { computed, defineAsyncComponent, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { api } from '../api/client';
import type { HistoryField, HistoryOrigin, HistoryYear, MeasuredValue } from '../api/contracts';
import HistoryDays from '../components/HistoryDays.vue';
import HistoryTable from '../components/HistoryTable.vue';
import { useOriginText } from '../components/origin-text';
import PartOfYearField from '../components/PartOfYearField.vue';
import PlaceFacts from '../components/PlaceFacts.vue';
import PlaceField from '../components/PlaceField.vue';
import { usePlaceText } from '../components/place-text';
import StateMessage from '../components/StateMessage.vue';
import type { Spot } from '../components/WeatherMap.vue';
import { type LookedAt, placeFromQuery, placeToQuery } from '../domain/coordinates';
import { today } from '../domain/days';
import { readable } from '../domain/names';
import { MAX_DAYS, type PartOfYear, countDays, isPart, monthOf, wholeMonth } from '../domain/part-of-year';
import { DAILY } from '../domain/values';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { keepPlace, lastPlace } from '../last-place';
import { useLoad } from '../load';
import { narrow } from '../preferences';
import { sourceName } from '../session';

const WeatherMap = defineAsyncComponent(() => import('../components/WeatherMap.vue'));

const route = useRoute();
const router = useRouter();
const dialog = useDialog();
const { t, number, amount, month, span, fullDay, language } = useText();
const { describe } = useFeedback();
const { title } = usePlaceText();
const origins = useOriginText();

// The address holds the question, so that it can be sent to somebody.
const place = ref<LookedAt | null>(null);
const part = ref<PartOfYear>(wholeMonth(1));
watch(() => route.query, (query) => {
  if (route.name !== 'history') return;
  place.value = placeFromQuery(query) ?? lastPlace();
  part.value = isPart(query.from) && isPart(query.until) ? { from: query.from, until: query.until } : wholeMonth(Number(today().slice(5, 7)));
}, { immediate: true });
function ask(next: { place?: LookedAt; part?: PartOfYear }): void {
  const asked = { place: place.value, part: part.value, ...next };
  [place.value, part.value] = [asked.place, asked.part];
  if (asked.place) void router.push({ query: { ...placeToQuery(asked.place), ...asked.part } });
}

const isLong = computed(() => countDays(part.value) > MAX_DAYS);
const { data, error, reload } = useLoad(() => api.history(place.value!, part.value.from, part.value.until, language.value));
const question = computed(() => (place.value ? [place.value.lat, place.value.lon, place.value.elevation, part.value.from, part.value.until].join() : ''));
watch([question, language], ([asked], old) => {
  if (!asked) return;
  keepPlace(place.value!);
  if (asked !== old[0]) data.value = null;
  if (!isLong.value) void reload();
}, { immediate: true });

const days = computed(() => (monthOf(part.value) ? month(monthOf(part.value)!) : span(`2024-${part.value.from}`, `2024-${part.value.until}`)));
/** With its year, or with both when the days go over the turn of the year. */
const daysIn = ({ year, from, until }: HistoryYear) => (from.slice(0, 4) === until.slice(0, 4) ? `${days.value} ${year}` : t('span', { from: fullDay(from), until: fullDay(until) }));
const open = (year: HistoryYear) =>
  dialog.open(HistoryDays, { title: `${daysIn(year)}, ${title(place.value!)}`, presentation: narrow.value ? 'sheet' : 'dialog' }, { year });

const known = computed(() => Object.keys(data.value?.origins ?? {}).length > 0);
const measured = computed(() => data.value?.years.filter((y) => y.warmest ?? y.coldest ?? y.wettest ?? y.rainAmount ?? y.snowDepth).length ?? 0);
const lead = computed(() => {
  const { years, firstYear, lastYear } = data.value!;
  return t(measured.value < years.length ? 'history.some' : 'history.all', { count: measured.value, from: firstYear, until: lastYear });
});
const extremes = computed(() => {
  const { warmest, coldest, wettest, deepestSnow } = data.value?.extremes ?? {};
  const fact = (name: string, value: MeasuredValue | undefined, text: (value: number) => string) => (value ? [{ name, value: text(value.value), when: fullDay(value.date) }] : []);
  return [
    ...fact(t('history.warmest'), warmest, (v) => amount(DAILY.temperatureMax, v)),
    ...fact(t('history.coldest'), coldest, (v) => amount(DAILY.temperatureMin, v)),
    ...fact(t('history.wettest'), wettest, (v) => amount(DAILY.rainAmount, v)),
    ...fact(t('history.deepest'), deepestSnow, (v) => `${number(v)}\u00a0cm`),
  ];
});
/** The others say what the page shows already. */
const notes = computed(() => (data.value?.notes ?? []).filter((n) => ['running_year', 'running_year_missing', 'incomplete_years'].includes(n.code)));
const unchecked = computed(() => data.value?.notes.find((n) => n.code === 'elevation_unknown'));

const FIELDS: HistoryField[] = ['temperatureMax', 'temperatureMin', 'rainAmount', 'snowDepth'];
const names = (fields: HistoryField[]) => fields.map((field) => t(`value.${field}`)).join(', ');
const unknown = computed(() => FIELDS.filter((field) => !data.value?.origins[field]));
/** Each station once, with the values it has enough days of in the same number of years. */
const groups = computed(() => {
  const found = new Map<string, { origin: HistoryOrigin; complete: Map<number, HistoryField[]> }>();
  for (const field of FIELDS) {
    const origin = data.value?.origins[field];
    if (!origin) continue;
    const group = found.get(origin.stationId) ?? { origin, complete: new Map<number, HistoryField[]>() };
    group.complete.set(origin.completeYears, [...(group.complete.get(origin.completeYears) ?? []), field]);
    found.set(origin.stationId, group);
  }
  return [...found.values()];
});
const stations = computed<Spot[]>(() => groups.value.map(({ origin: o }) => ({ id: o.stationId, lat: o.lat, lon: o.lon, name: readable(o.station), as: 'hit' })));
const credits = computed(() => data.value?.sources.map((s) => s.attribution ?? s.name).join('. '));
</script>

<template>
  <div class="page">
    <div class="content">
      <form class="ask" @submit.prevent>
        <PlaceField :model-value="place" :label="t('place.label')" @update:model-value="(next) => next && ask({ place: next })" />
        <PartOfYearField :model-value="part" @update:model-value="ask({ part: $event })" />
      </form>

      <StateMessage v-if="!place" icon="history" :title="t('history.start.title')" :text="t('history.start.text')" class="start" />
      <template v-else>
        <header>
          <h1>{{ t('history.title', { days, place: title(place) }) }}</h1>
          <PlaceFacts :place="place" @change="ask({ place: $event })" />
        </header>

        <CoarNotice v-if="isLong" variant="error">{{ t('history.long', { count: MAX_DAYS }) }}</CoarNotice>
        <CoarNotice v-else-if="error" variant="error">{{ describe(error) }} <CoarButton size="xs" variant="ghost" @click="reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
        <div v-else-if="!data" class="panel waiting"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
        <StateMessage v-else-if="!known" icon="history" :title="t('history.nothing.title')" :text="t('history.nothing.text')" class="start" />
        <template v-else>
          <p class="muted lead">{{ lead }}</p>
          <CoarNotice v-if="unchecked" variant="info" class="lead">{{ unchecked.text }}</CoarNotice>
          <dl v-if="extremes.length" class="panel extremes num">
            <div v-for="f in extremes" :key="f.name"><dt class="muted">{{ f.name }}</dt><dd class="value">{{ f.value }}</dd><dd>{{ f.when }}</dd></div>
          </dl>

          <section class="panel">
            <h2>{{ t('history.years') }}</h2>
            <p class="muted lead">{{ t(part.from === part.until ? 'history.barsOfDay' : 'history.bars') }} {{ t('history.click') }}</p>
            <HistoryTable :answer="data" :label="t('history.label', { days, from: data.firstYear, until: data.lastYear })" @open="open" />
            <ul class="notes muted small">
              <li v-for="note in notes" :key="note.code">{{ note.text }}</li>
              <li v-if="data.origins.snowDepth">{{ t('history.noSnow') }}</li>
            </ul>
          </section>

          <section class="panel origins">
            <div>
              <h2>{{ t('look.from') }}</h2>
              <ul>
                <li v-for="{ origin, complete } in groups" :key="origin.stationId">
                  <div class="top"><strong>{{ readable(origin.station) }}</strong><CoarTag size="s">{{ t('kind.measured') }}</CoarTag></div>
                  <p v-for="[count, fields] in complete" :key="count">{{ t('history.complete', { values: names(fields), count, all: data.years.length }) }}</p>
                  <p class="muted small">{{ sourceName(origin.source) }}, {{ origins.situation(origin) }}</p>
                </li>
                <li v-if="unknown.length">
                  <strong>{{ t('look.unknown.title') }}</strong>
                  <p>{{ names(unknown) }}</p>
                  <p class="muted small">{{ t('history.unknown') }}</p>
                </li>
              </ul>
              <p class="muted small">{{ credits }}. {{ t('look.summary') }}</p>
            </div>
            <div class="map"><WeatherMap :label="t('look.map')" :spots="stations" :center="{ lat: place.lat, lon: place.lon, name: title(place) }" spokes embedded /></div>
          </section>
        </template>
      </template>
    </div>
  </div>
</template>

<style scoped>
.ask { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1.4fr); align-items: end; gap: var(--coar-spacing-m); }
.start { margin-top: 48px; }
header { margin: var(--coar-spacing-xl) 0 var(--coar-spacing-s); }
.lead { margin: 4px 0 var(--coar-spacing-m); }
.waiting { display: grid; place-items: center; min-height: 340px; }
.extremes { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: var(--coar-spacing-m) var(--coar-spacing-l); }
dt { font-size: 14px; }
.value { font-size: 28px; font-weight: 600; line-height: 1.25; }
section { margin-top: var(--coar-spacing-l); }
.notes { display: grid; gap: 4px; margin-top: 12px; }
.origins { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--coar-spacing-xl); }
.origins ul { margin: 8px 0; }
.origins li { padding: 12px 0; }
.origins li + li { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.top { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.map { overflow: hidden; min-height: 320px; border-radius: var(--coar-card-radius); }
@container page (max-width: 900px) { .ask, .origins { grid-template-columns: minmax(0, 1fr); } .origins { gap: var(--coar-spacing-m); } .map { min-height: 0; height: 260px; } }
@container page (max-width: 720px) { header { margin-top: var(--coar-spacing-l); } .extremes { grid-template-columns: repeat(2, minmax(0, 1fr)); } .value { font-size: 22px; } }
</style>

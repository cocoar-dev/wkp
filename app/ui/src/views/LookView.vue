<script setup lang="ts">
import { CoarButton, CoarIcon, CoarNotice, CoarSpinner, CoarTag, useDialog } from '@cocoar/vue-ui';
import { computed, defineAsyncComponent, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { api, type When } from '../api/client';
import type { Field, MonthField } from '../api/contracts';
import DateField from '../components/DateField.vue';
import { useOriginText } from '../components/origin-text';
import PlaceFacts from '../components/PlaceFacts.vue';
import PlaceField from '../components/PlaceField.vue';
import { usePlaceText } from '../components/place-text';
import StateMessage from '../components/StateMessage.vue';
import ValueDialog from '../components/ValueDialog.vue';
import type { Spot } from '../components/WeatherMap.vue';
import WeatherStrip from '../components/WeatherStrip.vue';
import YearTable from '../components/YearTable.vue';
import { type LookedAt, placeFromQuery, placeToQuery } from '../domain/coordinates';
import { addDays, monthsOf, periodProblem, today } from '../domain/days';
import { readable } from '../domain/names';
import { groupOrigins, isMeasured, pointOf, yearsOf } from '../domain/origins';
import { MONTH_FIELDS } from '../domain/values';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { keepPlace, lastPlace } from '../last-place';
import { useLoad } from '../load';
import { narrow } from '../preferences';
import { may } from '../session';
import { refreshWaiting } from '../waiting';

const WeatherMap = defineAsyncComponent(() => import('../components/WeatherMap.vue'));

const route = useRoute();
const router = useRouter();
const dialog = useDialog();
const { t, counted, day, month, language } = useText();
const { describe } = useFeedback();
const { title } = usePlaceText();
const origins = useOriginText();

// The address holds the question, so that it can be sent to somebody.
const isDate = (value: unknown): value is string => typeof value === 'string' && /^\d{4}-\d\d-\d\d$/.test(value) && !Number.isNaN(Date.parse(value));
const now = today();
const place = ref<LookedAt | null>(null);
const from = ref<string | null>(null);
const until = ref<string | null>(null);
watch(() => route.query, (query) => {
  if (route.name !== 'look') return;
  place.value = placeFromQuery(query) ?? lastPlace();
  from.value = isDate(query.from) ? query.from : now;
  until.value = isDate(query.until) ? query.until : addDays(from.value, 13);
}, { immediate: true });

function ask(next: { place?: LookedAt | null; from?: string | null; until?: string | null }): void {
  const asked = { place: place.value, from: from.value, until: until.value, ...next };
  if (next.from && asked.until && asked.until < next.from) asked.until = next.from;
  [place.value, from.value, until.value] = [asked.place, asked.from, asked.until];
  if (!asked.place) return;
  void router.push({ query: { ...placeToQuery(asked.place), ...(asked.from ? { from: asked.from } : {}), ...(asked.until ? { until: asked.until } : {}) } });
}

// The place may be a day behind the reader.
const problem = computed(() => periodProblem(from.value, until.value, addDays(now, -1)));
const weather = useLoad(() => api.weather(place.value!, from.value!, until.value!, language.value));
const climate = useLoad(() => api.climate(place.value!, language.value));
const spot = computed(() => (place.value ? [place.value.lat, place.value.lon, place.value.elevation].join() : ''));

watch([spot, language], ([where], old) => {
  if (!where) return;
  if (where !== old[0]) weather.data.value = climate.data.value = null;
  keepPlace(place.value!);
  void climate.reload();
}, { immediate: true });
watch([spot, from, until, language], () => {
  if (spot.value && !problem.value) void weather.reload();
}, { immediate: true });

const zone = computed(() => climate.data.value?.place.timeZone);
const meant = computed(() => {
  const typical = weather.data.value?.typical;
  return typical && !problem.value ? monthsOf(typical.from, typical.until) : [];
});
/** The same days in the last years, also when they are over. */
const past = computed(() => (place.value && from.value && until.value && from.value <= until.value ? { name: 'history', query: { ...placeToQuery(place.value), from: from.value.slice(5), until: until.value.slice(5) } } : null));
const years = computed(() => yearsOf(climate.data.value?.origins ?? {}));

async function open(heading: string, when: When, field: Field): Promise<void> {
  const changed = await dialog
    .open<boolean>(ValueDialog, { title: heading, presentation: narrow.value ? 'sheet' : 'dialog' }, { place: place.value!, when, field })
    .result.catch(() => false);
  if (!changed) return;
  void refreshWaiting();
  await Promise.all([climate.reload(), problem.value ? null : weather.reload()]);
}
const openMonth = (number: number, field: MonthField) =>
  open(t('dialog.month', { value: t(`value.${field}`), month: month(number), place: title(place.value!) }), { month: number }, field);
const openDay = (date: string) => open(t('dialog.day', { day: day(date), place: title(place.value!) }), { date }, 'temperatureMax');

const groups = computed(() => [
  ...groupOrigins(problem.value ? {} : (weather.data.value?.forecast?.origins ?? {})).map((group) => ({ ...group, of: t('origin.forecast') })),
  ...groupOrigins(climate.data.value?.origins ?? {}).map((group) => ({ ...group, of: t('origin.typical') })),
]);
const names = (fields: Field[]) => fields.map((field) => t(`value.${field}`)).join(', ');
const unknown = computed(() => (climate.data.value ? MONTH_FIELDS.filter((field) => !climate.data.value!.origins[field]) : []));
const byHand = computed(() => new Set([...(climate.data.value?.entries ?? []), ...(problem.value ? [] : (weather.data.value?.forecast?.entries ?? []))].map((e) => e.id)).size);
const credits = computed(() => {
  const used = new Set(groups.value.map((g) => g.origin.source));
  const all = [...(weather.data.value?.sources ?? []), ...(climate.data.value?.sources ?? [])].filter((s) => used.has(s.key));
  return [...new Set(all.map((s) => s.attribution ?? s.name))];
});
const stations = computed<Spot[]>(() => {
  const all = Object.values(climate.data.value?.origins ?? {});
  return [...new Map(all.map((o) => [`${o.source}/${o.stationId}`, o])).entries()].map(([id, o]) => ({ id, lat: o.lat, lon: o.lon, name: readable(o.station), as: 'hit' }));
});
function goTo(id: string): void {
  const found = Object.values(climate.data.value?.origins ?? {}).find((o) => `${o.source}/${o.stationId}` === id);
  if (found) ask({ place: { lat: found.lat, lon: found.lon, elevation: found.elevation ?? null, name: readable(found.station) } });
}
/** Notes that say something the page does not show already. */
const notes = computed(() => (weather.data.value?.notes ?? []).filter((n) => ['forecast_missing', 'forecast_outdated', 'past_days_left_out'].includes(n.code)));
const unchecked = computed(() => climate.data.value?.notes.concat(weather.data.value?.notes ?? []).find((n) => n.code === 'elevation_unknown'));
</script>

<template>
  <div class="page">
    <div class="content">
      <form class="ask" @submit.prevent>
        <PlaceField :model-value="place" :label="t('place.label')" class="where" @update:model-value="(next) => next && ask({ place: next })" />
        <DateField :model-value="from" :label="t('look.first')" :min="now" @update:model-value="ask({ from: $event })" />
        <DateField :model-value="until" :label="t('look.last')" :min="from ?? now" @update:model-value="ask({ until: $event })" />
      </form>

      <StateMessage v-if="!place" icon="map-pin" :title="t('look.start.title')" :text="t('look.start.text')" class="start" />
      <template v-else>
        <header>
          <h1>{{ title(place) }}</h1>
          <PlaceFacts :place="place" :zone="zone" @change="ask({ place: $event })" />
        </header>

        <div class="notes">
          <CoarNotice v-if="problem" variant="error">{{ t(`look.problem.${problem}`) }}</CoarNotice>
          <CoarNotice v-else-if="weather.error.value" variant="error">{{ describe(weather.error.value) }} <CoarButton size="xs" variant="ghost" @click="weather.reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
          <template v-else><CoarNotice v-for="note in notes" :key="note.code" variant="info">{{ note.text }}</CoarNotice></template>
          <CoarNotice v-if="unchecked" variant="info">{{ unchecked.text }}</CoarNotice>
        </div>
        <template v-if="!problem">
          <WeatherStrip v-if="weather.data.value" :answer="weather.data.value" :today="today(zone)" @day="(d) => openDay(d.date)" @enter="openMonth(meant[0]!, 'temperatureMax')" />
          <div v-else-if="!weather.error.value" class="panel waiting"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
        </template>
        <RouterLink v-if="past" class="past" :to="past"><CoarIcon name="history" size="s" />{{ t('look.past') }}</RouterLink>

        <section class="panel">
          <h2>{{ t('look.year') }}</h2>
          <p class="muted lead">{{ years ? t('look.years', { ...years }) : '' }} {{ t(may('edit') ? 'look.click.edit' : 'look.click.read') }}</p>
          <YearTable v-if="climate.data.value" :climate="climate.data.value" :meant="meant" @open="openMonth" />
          <CoarNotice v-else-if="climate.error.value" variant="error">{{ describe(climate.error.value) }} <CoarButton size="xs" variant="ghost" @click="climate.reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
          <div v-else class="waiting"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
        </section>

        <section v-if="climate.data.value" class="panel origins" :class="{ alone: !stations.length }">
          <div>
            <h2>{{ t('look.from') }}</h2>
            <ul>
              <li v-for="group in groups" :key="group.of + group.origin.source + pointOf(group.origin) + group.fields[0]">
                <div class="top">
                  <strong>{{ origins.name(group.origin) }}</strong><CoarTag size="s">{{ t(`kind.${group.origin.kind}`) }}</CoarTag>
                  <CoarTag v-if="isMeasured(group.origin) && !group.origin.recent" size="s" variant="warning">{{ t('origin.older') }}</CoarTag>
                </div>
                <p>{{ group.of }}: {{ names(group.fields) }}</p>
                <p class="muted small">{{ origins.line(group.origin) }}</p>
              </li>
              <li v-if="unknown.length">
                <strong>{{ t('look.unknown.title') }}</strong>
                <p>{{ t('origin.typical') }}: {{ names(unknown) }}</p>
                <p class="muted small">{{ t('look.unknown.text') }}</p>
              </li>
              <li v-if="byHand">
                <div class="top"><strong>{{ counted('look.byHand', byHand) }}</strong><CoarTag size="s" variant="accent">{{ t('kind.hand') }}</CoarTag></div>
                <p class="muted small">{{ t('look.byHandText') }}</p>
              </li>
            </ul>
            <p v-if="credits.length" class="muted small">{{ credits.join('. ') }}. {{ t('look.summary') }}</p>
          </div>
          <div v-if="stations.length" class="map"><WeatherMap :label="t('look.map')" :spots="stations" :center="{ lat: place.lat, lon: place.lon, name: title(place) }" spokes embedded @select="goTo" /></div>
        </section>
      </template>
    </div>
  </div>
</template>

<style scoped>
.ask { display: grid; grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr) minmax(0, 1fr); gap: var(--coar-spacing-m); }
.start { margin-top: 48px; }
header { margin: var(--coar-spacing-xl) 0 var(--coar-spacing-m); }
.notes { display: grid; gap: 10px; margin-bottom: var(--coar-spacing-m); }
.notes:empty { display: none; }
.waiting { display: grid; place-items: center; min-height: 340px; }
.past { display: inline-flex; align-items: center; gap: 8px; margin-top: 12px; font-size: 15px; }
.panel { margin-top: var(--coar-spacing-l); }
.lead { margin: 4px 0 12px; }
.origins { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--coar-spacing-xl); }
.origins.alone { grid-template-columns: minmax(0, 1fr); }
ul { margin: 8px 0; }
li { padding: 12px 0; }
li + li { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.top { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.map { overflow: hidden; min-height: 320px; border-radius: var(--coar-card-radius); }
@container page (max-width: 900px) { .origins { grid-template-columns: minmax(0, 1fr); gap: var(--coar-spacing-m); } .map { min-height: 0; height: 260px; } }
@container page (max-width: 720px) { .ask { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; } .where { grid-column: 1 / -1; } header { margin-top: var(--coar-spacing-l); } }
</style>

<script setup lang="ts">
import { CoarButton, CoarFormField, CoarNotice, CoarNumberInput, CoarSegmentedControl, CoarSelect, CoarSpinner, CoarSwitch } from '@cocoar/vue-ui';
import { computed, defineAsyncComponent, onBeforeUnmount, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { api } from '../api/client';
import type { ClimateResult, MonthField } from '../api/contracts';
import PlaceField from '../components/PlaceField.vue';
import { usePlaceText } from '../components/place-text';
import type { Spot } from '../components/WeatherMap.vue';
import { placeToQuery } from '../domain/coordinates';
import { today } from '../domain/days';
import { readable } from '../domain/names';
import { MAX_RADIUS, type Order, askedFields, crossed, fromQuery, noLimits, toQuery, toQuestion } from '../domain/search';
import { MONTHLY, MONTH_FIELDS } from '../domain/values';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { useLoad } from '../load';
import { sourceName } from '../session';

const WeatherMap = defineAsyncComponent(() => import('../components/WeatherMap.vue'));

const route = useRoute();
const router = useRouter();
const { t, counted, number, amount, month, language } = useText();
const { describe } = useFeedback();
const { title } = usePlaceText();

const search = ref(fromQuery(route.query, Number(today().slice(5, 7))));
const all = ref(askedFields(search.value.limits).some((field) => field !== 'temperatureMax' && field !== 'rainDayShare'));
const gaps = ref(false);
const selected = ref<string | null>(null);
const view = ref<'list' | 'map'>('list');

const rows = computed(() => MONTH_FIELDS.filter((field) => all.value || field === 'temperatureMax' || field === 'rainDayShare' || asked.value.includes(field)));
const asked = computed(() => askedFields(search.value.limits));
const wrong = computed(() => crossed(search.value.limits));
const months = computed(() => Array.from({ length: 12 }, (_, i) => ({ value: i + 1, label: month(i + 1) })));
const orders = computed(() => (['near', 'warm', 'dry'] as const).filter((order) => order !== 'near' || search.value.around).map((order) => ({ value: order, label: t(`search.${order}`) })));

const { data, error, loading, reload } = useLoad(() => api.search(toQuestion(search.value, language.value)));

const question = computed(() => JSON.stringify(toQuery(search.value)));
let resting: ReturnType<typeof setTimeout> | undefined;
watch(() => search.value.around, (around, before) => {
  // Without a place nothing is near, and with a new one the nearest are what people look for.
  if (!around && search.value.order === 'near') search.value.order = 'warm';
  if (around && !before) search.value.order = 'near';
});
watch([question, language], () => {
  clearTimeout(resting);
  resting = setTimeout(() => {
    if (wrong.value) return;
    void router.replace({ query: toQuery(search.value) });
    void reload();
  }, 300);
});
if (!wrong.value) void reload();
onBeforeUnmount(() => clearTimeout(resting));
// The link in the navigation starts anew, and the way back comes here with another question.
watch(() => route.query, (query) => {
  if (route.name !== 'search') return;
  const next = fromQuery(query, Number(today().slice(5, 7)));
  if (JSON.stringify(toQuery(next)) !== question.value) search.value = next;
});

const key = (result: ClimateResult) => `${result.source}/${result.stationId}`;
const results = computed(() => data.value?.results ?? []);
watch(results, (found) => {
  if (!found.some((r) => key(r) === selected.value)) selected.value = found[0] ? key(found[0]) : null;
});

const spots = computed<Spot[]>(() => {
  // The positions have three digits, the results more.
  const at = (lat: number, lon: number) => `${lat.toFixed(3)} ${lon.toFixed(3)}`;
  const listed = new Set(results.value.map((r) => at(r.lat, r.lon)));
  const more = (data.value?.positions?.fitting ?? []).filter(([lat, lon]) => !listed.has(at(lat, lon)));
  return [
    ...results.value.map((r): Spot => ({ id: key(r), lat: r.lat, lon: r.lon, name: readable(r.station), value: r.values.temperatureMax === undefined ? undefined : amount(MONTHLY.temperatureMax, r.values.temperatureMax), as: 'hit' })),
    ...more.map(([lat, lon]): Spot => ({ id: `more ${at(lat, lon)}`, lat, lon, name: '', as: 'more' })),
    ...(gaps.value ? (data.value?.positions?.unknown ?? []) : []).map(([lat, lon]): Spot => ({ id: `gap ${at(lat, lon)}`, lat, lon, name: '', as: 'gap' })),
  ];
});
const hasMore = computed(() => spots.value.some((s) => s.as === 'more'));
const center = computed(() => search.value.around && { lat: search.value.around.lat, lon: search.value.around.lon, name: title(search.value.around) });

function select(id: string): void {
  if (!results.value.some((r) => key(r) === id)) return;
  selected.value = id;
  document.getElementById(`result-${id}`)?.scrollIntoView({ block: 'nearest' });
}
const facts = (result: ClimateResult) => MONTH_FIELDS.filter((field) => field !== 'rainAmount' || asked.value.includes(field)).filter((field) => result.values[field] !== undefined);
const lookAt = (r: ClimateResult) => ({ name: 'look', query: placeToQuery({ lat: r.lat, lon: r.lon, elevation: r.elevation ?? null, name: readable(r.station) }) });
function about(r: ClimateResult): string {
  const years = r.years.temperatureMax ?? Object.values(r.years)[0];
  const parts = [r.elevation === undefined ? sourceName(r.source) : t('search.measured', { source: sourceName(r.source), elevation: number(r.elevation) })];
  if (years) parts.push(counted('search.years', years.years));
  return `${parts.join(', ')}.${r.nearby ? ` ${counted('search.nearby', r.nearby)}.` : ''}`;
}
const limitLabel = (field: MonthField, end: 'limitFrom' | 'limitTo') => t(`search.${end}`, { value: t(`value.${field}`) });
</script>

<template>
  <div class="split" :class="`show-${view}`">
    <section class="side">
      <form class="ask" @submit.prevent>
        <h1>{{ t('search.title') }}</h1>
        <div class="where">
          <CoarFormField :label="t('search.month')"><CoarSelect :model-value="search.month" :options="months" @update:model-value="(value) => value && (search.month = Number(value))" /></CoarFormField>
          <CoarFormField v-if="search.around" :label="t('search.radius')">
            <CoarNumberInput :model-value="search.radiusKm" :min="10" :max="MAX_RADIUS" :step="100" suffix="km" clamp-on-blur @update:model-value="(value) => value && value > 0 && (search.radiusKm = value)" />
          </CoarFormField>
          <PlaceField v-model="search.around" class="around" :label="t('search.around')" :placeholder="t('search.everywhere')" size="m" clearable />
        </div>
        <div class="limits">
          <div v-for="field in rows" :key="field" class="limit">
            <span>{{ t(`value.${field}`) }}</span>
            <label class="visually-hidden" :for="`${field}-from`">{{ limitLabel(field, 'limitFrom') }}</label>
            <CoarNumberInput :id="`${field}-from`" v-model="search.limits[field].from" size="s" :placeholder="t('search.from')" :suffix="MONTHLY[field].unit" :decimals="MONTHLY[field].digits" />
            <label class="visually-hidden" :for="`${field}-to`">{{ limitLabel(field, 'limitTo') }}</label>
            <CoarNumberInput :id="`${field}-to`" v-model="search.limits[field].to" size="s" :placeholder="t('search.to')" :suffix="MONTHLY[field].unit" :decimals="MONTHLY[field].digits" />
          </div>
          <CoarButton variant="ghost" size="s" :icon-start="all ? 'x' : 'plus'" :aria-expanded="all" @click="all = !all">{{ t(all ? 'search.less' : 'search.more') }}</CoarButton>
        </div>
      </form>

      <CoarNotice v-if="wrong" variant="error" class="problem">{{ t('search.crossed', { value: t(`value.${wrong}`) }) }}</CoarNotice>
      <CoarNotice v-else-if="error" variant="error" class="problem">{{ describe(error) }} <CoarButton size="xs" variant="ghost" @click="reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
      <div v-else-if="!data" class="loading"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
      <template v-else>
        <div class="found" :aria-busy="loading">
          <p role="status">
            <strong class="num">{{ counted('search.fits', data.stations) }}</strong>
            <template v-if="data.unknown">{{ ' ' }}{{ counted('search.unknown', data.unknown, { values: asked.map((field) => t(`value.${field}`)).join(', ') }) }}</template>
          </p>
          <CoarSwitch v-if="data.unknown" v-model="gaps" size="s" :label="t('search.showUnknown')" />
          <CoarSegmentedControl v-if="data.stations" :model-value="search.order" size="xs" :aria-label="t('search.order')" :options="orders" @update:model-value="search.order = $event as Order" />
        </div>
        <ul v-if="results.length" class="results" :aria-label="t('search.results')">
          <li v-for="result in results" :id="`result-${key(result)}`" :key="key(result)" :class="{ on: key(result) === selected }">
            <button type="button" class="plain result" :aria-expanded="key(result) === selected" @click="selected = key(result)">
              <span class="place-name">{{ readable(result.station) }}</span>
              <span class="muted num">{{ result.distanceKm === undefined ? '' : `${number(result.distanceKm)} km` }}</span>
              <span class="facts num">
                <span v-for="field in facts(result)" :key="field" :class="{ asked: asked.includes(field) }"><i :class="field" /><span class="visually-hidden">{{ t(`value.${field}`) }}</span>{{ amount(MONTHLY[field], result.values[field]!) }}</span>
              </span>
            </button>
            <div v-if="key(result) === selected" class="more">
              <p v-if="result.values.text">{{ result.values.text }}</p>
              <p class="muted small">{{ about(result) }}</p>
              <CoarButton size="s" variant="secondary" icon-end="arrow-right" @click="router.push(lookAt(result))">{{ t('search.look') }}</CoarButton>
            </div>
          </li>
          <li v-if="data.stations > results.length" class="muted small rest">{{ t('search.first', { count: results.length }) }}</li>
        </ul>
        <div v-else class="none">
          <p class="place-name">{{ t('search.none.title') }}</p>
          <p class="muted">{{ t('search.none.text') }}</p>
          <CoarButton v-if="asked.length" size="s" variant="secondary" @click="search.limits = noLimits()">{{ t('search.none.action') }}</CoarButton>
        </div>
      </template>
    </section>
    <div class="map">
      <WeatherMap :label="t('search.map')" :spots="spots" :selected="selected" :center="center" :radius-km="search.around ? search.radiusKm : 0" @select="select" />
      <p class="legend small">
        <span><i class="hit" />{{ t('search.legend.hit') }}</span>
        <span v-if="hasMore"><i class="also" />{{ t('search.legend.more') }}</span>
        <span v-if="gaps && data?.unknown"><i class="gap" />{{ t('search.legend.gap') }}</span>
      </p>
    </div>
    <div class="flip"><CoarButton :icon-start="view === 'list' ? 'map' : 'list'" @click="view = view === 'list' ? 'map' : 'list'">{{ t(view === 'list' ? 'search.showMap' : 'search.showList') }}</CoarButton></div>
  </div>
</template>

<style scoped>
.split { position: relative; display: grid; grid-template-columns: 480px minmax(0, 1fr); height: 100%; }
.side { display: flex; flex-direction: column; min-height: 0; overflow-y: auto; border-right: 1px solid var(--coar-border-neutral-tertiary); background: var(--coar-background-neutral-primary); container: side / inline-size; }
h1 { font-size: 22px; letter-spacing: -0.01em; }
.ask { display: grid; gap: 14px; padding: var(--coar-spacing-l) var(--coar-spacing-l) 10px; }
.where { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px; }
.around { grid-column: 1 / -1; }
.limits { display: grid; justify-items: start; gap: 6px; }
.limit { position: relative; display: grid; grid-template-columns: minmax(0, 1fr) 104px 104px; align-items: center; gap: 10px; width: 100%; }
.problem { margin: 0 var(--coar-spacing-l) var(--coar-spacing-m); }
.loading { display: grid; place-items: center; padding: 48px; }
.found { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px 16px; padding: 12px var(--coar-spacing-l); border-block: 1px solid var(--coar-border-neutral-tertiary); background: var(--typical); }
.found p { flex-basis: 100%; }
.results { padding: var(--coar-spacing-s) 12px; }
.result { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 2px 12px; width: 100%; padding: 10px 12px; border-radius: var(--coar-card-radius); }
.result:hover, .on { background: var(--canvas); }
.result .place-name { font-size: 18px; }
.on { border-radius: var(--coar-card-radius); }
.on .place-name { color: var(--coar-text-accent-primary); }
.facts { display: flex; flex-wrap: wrap; grid-column: 1 / -1; gap: 0 18px; color: var(--coar-text-neutral-secondary); font-size: 15px; }
.facts > span { display: inline-flex; align-items: center; gap: 6px; }
.facts .asked { color: var(--coar-text-neutral-primary); font-weight: 600; }
.facts i { width: 8px; height: 8px; border-radius: 50%; background: var(--wx-rain); }
.facts .temperatureMax { background: var(--wx-warm); }
.facts .temperatureMin { background: var(--wx-warm-wash); }
.facts .sunshineHours { background: var(--wx-sun); }
.more { display: grid; justify-items: start; gap: 6px; padding: 0 12px 14px; }
.rest { padding: 12px; }
.none { display: grid; justify-items: start; gap: 10px; padding: var(--coar-spacing-xl) var(--coar-spacing-l); }
.none .place-name { font-size: 20px; }
.map { position: relative; min-width: 0; }
.legend { position: absolute; top: 12px; left: 12px; display: flex; flex-wrap: wrap; gap: 2px 16px; max-width: calc(100% - 24px); padding: 6px 14px; border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
.legend span { display: inline-flex; align-items: center; gap: 6px; }
.legend i { width: 10px; height: 10px; border-radius: 50%; background: var(--chart-ink); }
.legend .also { width: 6px; height: 6px; opacity: 0.7; }
.legend .gap { border: 1.5px solid var(--chart-ink); background: none; }
.flip { display: none; }
@container side (max-width: 420px) { .ask, .found { padding-inline: var(--coar-spacing-m); } .limit { grid-template-columns: minmax(0, 1fr) 92px 92px; gap: 8px; font-size: 15px; } }
@media (max-width: 1000px) { .split { grid-template-columns: 390px minmax(0, 1fr); } }
@media (max-width: 760px) {
  .split { display: block; }
  .side { height: 100%; border: 0; }
  .results { padding-bottom: 80px; }
  .map { position: absolute; inset: 0; }
  /* Hidden and not removed: both keep where the user was. */
  .show-list .map, .show-map .side { visibility: hidden; }
  .flip { position: absolute; z-index: 3; bottom: 16px; left: 50%; display: block; border-radius: var(--coar-button-radius); box-shadow: var(--coar-shadow-l); transform: translateX(-50%); }
}
</style>

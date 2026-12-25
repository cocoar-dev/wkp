<script setup lang="ts">
import { CoarButton, CoarFormField, CoarNotice, CoarSpinner, CoarTable, CoarTag, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { computed, defineAsyncComponent, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { api } from '../api/client';
import type { ChangedStation, DeliveryChanges, HistoryField, MonthField, SealedDelivery } from '../api/contracts';
import { useFindingText } from '../components/finding-text';
import type { Spot } from '../components/WeatherMap.vue';
import { readable } from '../domain/names';
import { MONTHLY, MONTH_FIELDS } from '../domain/values';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { useLoad } from '../load';
import { isHistory, sourceName } from '../session';
import { refreshWaiting } from '../waiting';

const WeatherMap = defineAsyncComponent(() => import('../components/WeatherMap.vue'));

const props = defineProps<{ id: number }>();
const router = useRouter();
const dialog = useDialog();
const { t, number, amount, month, monthShort, moment } = useText();
const { describe, done, fail } = useFeedback();
const finding = useFindingText();

const field = ref<MonthField>();
const isOpen = (d: SealedDelivery) => d.status === 'checked' || d.status === 'blocked';
const { data, error, reload } = useLoad(async (): Promise<{ delivery: SealedDelivery; changes: DeliveryChanges | null }> => {
  const delivery = await api.delivery(props.id);
  // What was decided is compared with nothing any more.
  return { delivery, changes: isOpen(delivery) ? await api.changes(props.id, field.value) : null };
});
watch([() => props.id, field], () => void reload(), { immediate: true });

const delivery = computed(() => data.value?.delivery);
const changes = computed(() => data.value?.changes);
const compared = computed(() => changes.value?.field);
const isFirst = computed(() => !!changes.value && changes.value.quantities.every((q) => !q.published));

const selected = ref<string | null>(null);
watch(changes, (next) => {
  if (!next?.stations.some((s) => s.id === selected.value)) selected.value = next?.stations[0]?.id ?? null;
});
const chosen = computed(() => changes.value?.stations.find((s) => s.id === selected.value));
const spots = computed<Spot[]>(() => [
  ...(changes.value?.stations ?? []).map((s): Spot => ({ id: s.id, lat: s.lat, lon: s.lon, name: readable(s.name), as: 'hit' })),
  ...(changes.value?.unchanged ?? []).map(([lat, lon]): Spot => ({ id: `${lat} ${lon}`, lat, lon, name: '', as: 'other' })),
]);
const mean = (values: number[]) => values.reduce((a, b) => a + b, 0) / values.length;
const say = (value: number) => amount(MONTHLY[compared.value!], value);
/** Bars start at zero, so a temperature below it hangs down. */
const scale = computed(() => {
  const all = chosen.value ? [...chosen.value.before, ...chosen.value.after] : [];
  const [low, high] = [Math.min(0, ...all), Math.max(0, ...all)];
  return { low, room: high - low || 1 };
});
const bar = (value: number) => ({ bottom: `${((Math.min(0, value) - scale.value.low) / scale.value.room) * 100}%`, height: `${(Math.abs(value) / scale.value.room) * 100}%` });
const barText = ({ before, after }: ChangedStation, i: number) => t('delivery.bar', { month: month(i + 1), before: say(before[i]!), after: say(after[i]!) });
/** Single days have no months to show side by side. */
const days = computed(() => !!delivery.value && isHistory(delivery.value.source));
const canShow = (field: MonthField | HistoryField): field is MonthField => !days.value && (MONTH_FIELDS as string[]).includes(field);

const deciding = ref<'reject' | 'force' | null>(null);
const note = ref('');
const tried = ref(false);
const busy = ref(false);
function start(what: 'reject' | 'force' | null): void {
  deciding.value = what;
  tried.value = false;
}
async function run(action: () => Promise<unknown>, what: 'published' | 'rejected'): Promise<void> {
  busy.value = true;
  try {
    await action();
    done(t(`delivery.${what}.title`), t(`delivery.${what}.text`));
    void refreshWaiting();
    await router.push({ name: 'sources' });
  } catch (problem) {
    fail(problem);
    await reload();
  } finally {
    busy.value = false;
  }
}
function decide(): void {
  tried.value = true;
  const text = note.value.trim();
  if (!text) return;
  if (deciding.value === 'reject') void run(() => api.reject(props.id, text), 'rejected');
  else void run(() => api.publish(props.id, true, text), 'published');
}
async function publish(): Promise<void> {
  const sure = await dialog.confirm({
    title: t('delivery.confirm.title', { source: sourceName(delivery.value!.source) }),
    message: t('delivery.confirm.text'),
    confirmText: t('delivery.publish'),
    cancelText: t('action.cancel'),
  }).result.catch(() => false);
  if (sure) await run(() => api.publish(props.id, false), 'published');
}
</script>

<template>
  <div class="page">
    <div class="content">
      <CoarButton variant="ghost" size="s" icon-start="arrow-left" @click="router.push({ name: 'sources' })">{{ t('nav.sources') }}</CoarButton>
      <h1>{{ t('delivery.title') }}</h1>
      <CoarNotice v-if="error" variant="error" class="lead">{{ describe(error) }} <CoarButton size="xs" variant="ghost" @click="reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
      <div v-else-if="!data || !delivery" class="loading"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
      <template v-else>
        <div class="lead">
          <p>{{ t(days ? 'delivery.leadDays' : 'delivery.lead', { source: sourceName(delivery.source), years: delivery.release.replace('-', '–'), time: moment(delivery.retrievedAt) }) }}</p>
          <ul v-if="delivery.findings.length" class="findings"><li v-for="f in delivery.findings" :key="f.code + f.detail" :class="{ strong: f.severity === 'blocking' }">{{ finding(f) }}</li></ul>
          <p class="muted">{{ t(days ? 'delivery.ruleDays' : 'delivery.rule') }}</p>
        </div>
        <CoarNotice v-if="delivery.status === 'published' || delivery.status === 'rejected'" :variant="delivery.status === 'published' ? 'success' : 'info'">
          {{ t(`delivery.decided.${delivery.status}`) }} {{ delivery.decisionNote }}
        </CoarNotice>
        <CoarNotice v-else-if="isFirst" variant="info">{{ t('delivery.first') }}</CoarNotice>

        <template v-if="changes && !isFirst">
          <section v-if="!days" class="panel compare">
            <div class="map">
              <WeatherMap :label="t('delivery.map')" :spots="spots" :selected="selected" embedded @select="selected = $event" />
              <p class="legend small"><span><i class="hit" />{{ t('delivery.changed') }}</span><span><i class="same" />{{ t('delivery.same') }}</span></p>
            </div>
            <div v-if="chosen && compared" class="station">
              <h2>{{ readable(chosen.name) }}</h2>
              <p>{{ t('delivery.mean', { value: t(`value.${compared}`), before: say(mean(chosen.before)), after: say(mean(chosen.after)) }) }}</p>
              <ol class="bars" :aria-label="t('delivery.bars', { value: t(`value.${compared}`), name: readable(chosen.name) })">
                <li v-for="(before, i) in chosen.before" :key="i" :title="barText(chosen, i)">
                  <span class="visually-hidden">{{ barText(chosen, i) }}</span>
                  <span class="pair" aria-hidden="true"><i class="before" :style="bar(before)" /><i class="after" :style="bar(chosen.after[i]!)" /></span>
                  <span class="muted" aria-hidden="true">{{ monthShort(i + 1).charAt(0) }}</span>
                </li>
              </ol>
              <p class="key small" aria-hidden="true"><span><i class="before" />{{ t('delivery.before') }}</span><span><i class="after" />{{ t('delivery.after') }}</span></p>
              <h3>{{ t('delivery.most') }}</h3>
              <ul class="most num">
                <li v-for="s in changes.stations.slice(0, 5)" :key="s.id">
                  <button type="button" class="plain" :aria-pressed="s.id === selected" @click="selected = s.id"><span>{{ readable(s.name) }}</span><span class="muted">{{ say(mean(s.before)) }}</span><span>{{ say(mean(s.after)) }}</span></button>
                </li>
              </ul>
            </div>
            <p v-else class="station">{{ t('delivery.calm') }}</p>
          </section>

          <section class="panel">
            <h2>{{ t('delivery.all') }}</h2>
            <div class="scroll">
              <CoarTable variant="plain">
                <thead><tr><th>{{ t('delivery.head.value') }}</th><th class="end">{{ t('delivery.head.before') }}</th><th class="end">{{ t('delivery.head.after') }}</th><th class="end">{{ t('delivery.head.far') }}</th><th /></tr></thead>
                <tbody>
                  <tr v-for="q in changes.quantities" :key="q.field">
                    <td><button v-if="q.both > 0 && canShow(q.field)" type="button" class="plain choose" :aria-pressed="q.field === compared" :aria-label="t('delivery.show', { value: t(`value.${q.field}`) })" @click="field = q.field">{{ t(`value.${q.field}`) }}</button><template v-else>{{ t(`value.${q.field}`) }}</template></td>
                    <td class="end num">{{ number(q.published) }}</td>
                    <td class="end num">{{ number(q.delivered) }}</td>
                    <td class="end num">{{ q.changed ? number(q.changed) : '–' }}</td>
                    <td><CoarTag v-if="q.forbids" size="s" variant="error">{{ t('delivery.stops') }}</CoarTag></td>
                  </tr>
                </tbody>
              </CoarTable>
            </div>
          </section>
        </template>

        <section v-if="isOpen(delivery)" class="decide">
          <template v-if="!deciding">
            <span>{{ t('delivery.waiting') }}</span>
            <div class="row">
              <CoarButton v-if="delivery.status === 'blocked'" variant="ghost" @click="start('force')">{{ t('delivery.force') }}</CoarButton>
              <CoarButton :variant="delivery.status === 'blocked' ? 'primary' : 'secondary'" icon-start="ban" @click="start('reject')">{{ t('delivery.reject') }}</CoarButton>
              <CoarButton v-if="delivery.status === 'checked'" :loading="busy" @click="publish">{{ t('delivery.publish') }}</CoarButton>
            </div>
          </template>
          <form v-else @submit.prevent="decide">
            <CoarFormField :label="t(deciding === 'reject' ? 'delivery.whyReject' : 'delivery.whyForce')" required :error="tried && !note.trim() ? t('delivery.whyMissing') : ''"><CoarTextInput v-model="note" :maxlength="500" /></CoarFormField>
            <div class="row">
              <CoarButton variant="secondary" @click="start(null)">{{ t('action.back') }}</CoarButton>
              <CoarButton type="submit" :loading="busy" :variant="deciding === 'force' ? 'danger' : 'primary'">{{ t(deciding === 'reject' ? 'delivery.rejectNow' : 'delivery.publish') }}</CoarButton>
            </div>
          </form>
        </section>
      </template>
    </div>
  </div>
</template>

<style scoped>
h1 { margin-top: 12px; }
.lead { display: grid; gap: 6px; max-width: 72ch; margin: 10px 0 var(--coar-spacing-l); }
.findings { padding-left: 20px; list-style: disc; }
.strong { font-weight: 600; }
.loading { display: grid; place-items: center; min-height: 300px; }
.panel { margin-top: var(--coar-spacing-l); }
.compare { display: grid; grid-template-columns: minmax(0, 1.25fr) minmax(0, 1fr); overflow: hidden; padding: 0; }
.station { padding: var(--coar-spacing-l); }
.station h2 { font-size: 25px; }
.map { position: relative; min-height: 460px; }
.legend { position: absolute; top: 12px; left: 12px; display: flex; gap: 16px; padding: 6px 12px; border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
.legend span, .key span { display: inline-flex; align-items: center; gap: 6px; }
.legend i { width: 10px; height: 10px; border-radius: 50%; background: var(--chart-ink); }
.legend .same { width: 6px; height: 6px; opacity: 0.35; }
.bars { display: grid; grid-template-columns: repeat(12, 1fr); margin-top: var(--coar-spacing-m); font-size: 13px; text-align: center; }
.pair { position: relative; display: grid; grid-template-columns: 9px 9px; justify-content: center; gap: 2px; height: 120px; border-bottom: 1px solid var(--coar-border-neutral); }
.pair i { position: relative; align-self: end; border-radius: var(--coar-radius-xs) var(--coar-radius-xs) 0 0; }
.before { background: var(--coar-text-neutral-disabled); }
.after { background: var(--wx-rain); }
.key { display: flex; gap: 16px; margin-top: 8px; }
.key i { width: 10px; height: 10px; border-radius: var(--coar-radius-xs); }
h3 { margin: var(--coar-spacing-l) 0 4px; }
.most button { display: grid; grid-template-columns: minmax(0, 1fr) 64px 64px; width: calc(100% + 16px); margin: 0 -8px; padding: 7px 8px; border-radius: var(--coar-card-radius); }
.most button > :nth-child(n + 2) { text-align: right; }
.most button:hover, .most [aria-pressed='true'] { background: var(--canvas); }
.end { text-align: right !important; }
.choose:hover { text-decoration: underline; }
.choose[aria-pressed='true'] { font-weight: 650; }
.scroll { overflow-x: auto; margin-top: 8px; }
.decide { position: sticky; z-index: 3; bottom: 0; display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px 24px; margin-top: var(--coar-spacing-l); padding: var(--coar-spacing-m) var(--coar-spacing-l); border: 1px solid var(--coar-border-neutral); border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
.decide form { display: flex; flex: 1; flex-wrap: wrap; align-items: end; gap: 16px; }
.decide form > :first-child { flex: 1 1 320px; }
@container page (max-width: 900px) { .compare { grid-template-columns: minmax(0, 1fr); } .map { min-height: 320px; } }
@container page (max-width: 720px) { .compare { padding: 0; } .decide { position: static; } }
</style>

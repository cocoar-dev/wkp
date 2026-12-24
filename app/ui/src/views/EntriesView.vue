<script setup lang="ts">
import { CoarButton, CoarNotice, CoarSegmentedControl, CoarSpinner, CoarTag, useDialog } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { api } from '../api/client';
import type { EntryInfo, KnownValue } from '../api/contracts';
import { usePlaceText } from '../components/place-text';
import { placeToQuery } from '../domain/coordinates';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { useLoad } from '../load';
import { may } from '../session';
import { refreshWaiting } from '../waiting';

const dialog = useDialog();
const { t, known, number, day, month, moment } = useText();
const { describe, done, fail } = useFeedback();
const { title } = usePlaceText();

const tab = ref<'current' | 'past'>('current');
const current = useLoad(() => api.entries());
const past = useLoad(() => api.entries(true));
void current.reload();
watch(tab, (now) => now === 'past' && past.reload());

const shown = computed(() => (tab.value === 'past' ? past : current));
const entries = computed(() => shown.value.data.value?.entries ?? []);
const reviews = computed(() => current.data.value?.entries.filter((e) => e.state === 'review') ?? []);
const tabs = computed(() => [
  { value: 'current', label: t('entries.current') },
  { value: 'past', label: t('entries.past', { count: number(current.data.value?.past ?? 0) }) },
]);

const say = (e: EntryInfo, value: KnownValue | undefined) => known(e.field, !!e.date, value);
const where = (e: EntryInfo) => title({ lat: e.lat, lon: e.lon, elevation: e.elevation ?? null, name: e.place ?? null });
const what = (e: EntryInfo) => t('entries.what', { value: t(`value.${e.field}`), when: e.date ? day(e.date) : month(e.month!) });
const about = (e: EntryInfo) =>
  t(e.recordedBy ? 'entries.by' : 'entries.plain', { who: e.recordedBy ?? '', time: moment(e.recordedAt), origin: e.origin, reach: e.radiusKm ? t('entries.radius', { radius: number(e.radiusKm) }) : t('entries.station') });
const visit = (e: EntryInfo) => ({
  name: 'look',
  query: { ...placeToQuery({ lat: e.lat, lon: e.lon, elevation: e.elevation ?? null, name: e.place ?? null }), ...(e.date && e.state === 'current' ? { from: e.date } : {}) },
});

const busy = ref<string | null>(null);
async function run(e: EntryInfo, action: () => Promise<unknown>, heading: string, text: string): Promise<void> {
  busy.value = e.id;
  try {
    await action();
    done(heading, text);
  } catch (error) {
    fail(error);
  } finally {
    // Also after a refusal: somebody else may have decided.
    await Promise.all([current.reload(), tab.value === 'past' ? past.reload() : null, refreshWaiting()]);
    busy.value = null;
  }
}
const accept = (e: EntryInfo) => run(e, () => api.retract(e.id, t('entries.accepted.note')), t('entries.accepted.title'), t('entries.accepted.text', { place: where(e), value: say(e, e.now) }));
const keep = (e: EntryInfo) => run(e, () => api.keep(e.id), t('entries.kept.title'), t('entries.kept.text'));
async function retract(e: EntryInfo): Promise<void> {
  const sure = await dialog.confirm({
    title: t('entries.retract.title'),
    message: t(e.now ? 'entries.retract.known' : 'entries.retract.unknown', { place: where(e), value: say(e, e.now) }),
    confirmText: t('dialog.retract'),
    cancelText: t('action.cancel'),
  }).result.catch(() => false);
  if (sure) await run(e, () => api.retract(e.id), t('dialog.back.title'), t('dialog.back.text'));
}
</script>

<template>
  <div class="page">
    <div class="content">
      <section v-if="may('edit') && reviews.length" class="reviews">
        <h1>{{ t('entries.reviews') }}</h1>
        <p class="muted lead">{{ t('entries.reviewsText') }}</p>
        <article v-for="e in reviews" :key="e.id" class="panel">
          <h2>{{ where(e) }}</h2>
          <p>{{ what(e) }}</p>
          <dl class="num">
            <div><dt>{{ t('entries.then') }}</dt><dd class="muted">{{ say(e, e.known) }}</dd></div>
            <div class="mine"><dt>{{ t('entries.mine') }}</dt><dd>{{ say(e, e) }}</dd></div>
            <div><dt>{{ t('entries.now') }}</dt><dd>{{ say(e, e.now) }}</dd></div>
          </dl>
          <p>{{ e.reason }}</p>
          <p class="muted small">{{ about(e) }}</p>
          <div class="row">
            <CoarButton :disabled="busy !== null" @click="accept(e)">{{ t('entries.accept') }}</CoarButton>
            <CoarButton variant="secondary" :disabled="busy !== null" @click="keep(e)">{{ t('entries.keep') }}</CoarButton>
            <CoarButton variant="ghost" @click="$router.push(visit(e))">{{ t('entries.visit') }}</CoarButton>
          </div>
        </article>
      </section>

      <div class="head">
        <component :is="may('edit') && reviews.length ? 'h2' : 'h1'">{{ t('entries.title') }}</component>
        <CoarSegmentedControl v-model="tab" size="s" :aria-label="t('entries.which')" :options="tabs" />
      </div>
      <CoarNotice v-if="shown.error.value" variant="error">{{ describe(shown.error.value) }} <CoarButton size="xs" variant="ghost" @click="shown.reload()">{{ t('action.reload') }}</CoarButton></CoarNotice>
      <div v-else-if="!shown.data.value" class="loading"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
      <ul v-else-if="entries.length" class="list">
        <li v-for="e in entries" :key="e.id">
          <div class="where"><RouterLink class="plain place-name" :to="visit(e)">{{ where(e) }}</RouterLink><span>{{ what(e) }}</span></div>
          <div class="figure num"><strong :class="{ gone: tab === 'past' }">{{ say(e, e) }}</strong><span class="muted small">{{ e.known ? t('entries.instead', { value: say(e, e.known) }) : t('entries.newly') }}</span></div>
          <div class="why">
            <p>{{ e.reason }}</p>
            <p class="muted small">{{ about(e) }}</p>
            <p v-if="e.retractedAt" class="small">{{ t(e.retractedBy ? 'dialog.retractedBy' : 'dialog.retracted', { who: e.retractedBy ?? '', time: moment(e.retractedAt) }) }} {{ e.retractionNote }}</p>
            <p v-else-if="e.state === 'expired'" class="small">{{ t('dialog.expired') }}</p>
            <CoarTag v-else-if="e.date" size="s" variant="info">{{ t('entries.expires', { day: day(e.date) }) }}</CoarTag>
          </div>
          <CoarButton v-if="tab === 'current' && may('edit')" size="s" variant="ghost" icon-start="undo-2" :disabled="busy !== null" :aria-label="`${t('dialog.retract')}: ${where(e)}, ${what(e)}`" @click="retract(e)">{{ t('dialog.retract') }}</CoarButton>
        </li>
      </ul>
      <p v-else class="panel muted none">{{ t(tab === 'past' ? 'entries.nonePast' : 'entries.none') }}</p>
      <p v-if="may('edit')" class="muted">{{ t('entries.how') }}</p>
    </div>
  </div>
</template>

<style scoped>
.reviews { display: grid; gap: var(--coar-spacing-m); margin-bottom: 48px; }
.lead { margin-top: -8px; }
article { display: grid; gap: 4px; }
article h2 { font-size: 25px; }
article .row { margin-top: var(--coar-spacing-m); }
dl { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 2px; overflow: hidden; margin: var(--coar-spacing-m) 0; border-radius: var(--coar-card-radius); }
dl > div { padding: 14px 18px; background: var(--canvas); }
dt { color: var(--coar-text-neutral-secondary); font-size: 14px; }
dd { font-size: 26px; font-weight: 600; }
.mine { background: var(--typical); box-shadow: inset 0 3px 0 var(--coar-background-accent-primary); }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px 24px; }
.list { padding: 0 var(--coar-spacing-l); border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
.list, .none, .loading { margin: var(--coar-spacing-m) 0; }
.loading { display: grid; place-items: center; min-height: 200px; }
li { display: grid; grid-template-columns: 210px 130px minmax(0, 1fr) auto; align-items: start; gap: 8px 24px; padding: 18px 0; }
li + li { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.where { display: grid; justify-items: start; }
.where .place-name { font-size: 19px; }
.where .place-name:hover { color: var(--coar-text-accent-primary); }
.figure { display: grid; }
.figure strong { font-size: 19px; }
.figure .gone { font-weight: 500; text-decoration: line-through; }
.why { display: grid; justify-items: start; gap: 4px; max-width: 62ch; overflow-wrap: anywhere; }
@container page (max-width: 900px) { li { grid-template-columns: minmax(0, 1fr) auto; } .figure { justify-items: end; text-align: right; } .why { grid-column: 1 / -1; } }
@container page (max-width: 720px) { .list { padding: 0 var(--coar-spacing-m); } dl > div { padding: 10px; } dd { font-size: 20px; } dt { font-size: 13px; } }
</style>

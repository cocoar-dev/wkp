<script setup lang="ts">
import { CoarButton, CoarNotice, CoarSpinner, CoarTag, useDialog } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { useRouter } from 'vue-router';
import { api } from '../api/client';
import type { DeliveryDecision, IntakeInfo, SealedDelivery, SourceStatus } from '../api/contracts';
import { useFindingText } from '../components/finding-text';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { useLoad } from '../load';
import { isHistory, may, sourceName } from '../session';
import { refreshWaiting } from '../waiting';

const router = useRouter();
const dialog = useDialog();
const { t, number, moment, fullDay } = useText();
const { describe, done, fail } = useFeedback();
const finding = useFindingText();

const { data, error, reload } = useLoad(async () => {
  const [status, intake, deliveries] = await Promise.all([api.sources(), may('publish') ? api.intake() : [], may('publish') ? api.deliveries() : []]);
  return { ...status, intake, deliveries: deliveries.filter((d) => d.status === 'checked' || d.status === 'blocked') };
});
void reload();

const waits = computed(() => !!data.value && data.value.intake.length + data.value.deliveries.length > 0);
const years = (release: string) => release.replace('-', '–');
const amounts = ({ points = 0, values = 0 }: { points?: number; values?: number }) => ({ points: number(points), values: number(values) });

const busy = ref(false);
async function run(action: () => Promise<unknown>): Promise<void> {
  busy.value = true;
  try {
    await action();
  } catch (problem) {
    fail(problem);
  } finally {
    await Promise.all([reload(), refreshWaiting()]);
    busy.value = false;
  }
}
const seal = ({ id }: IntakeInfo) =>
  run(async () => {
    const { status } = await api.seal(id);
    done(t('sources.sealed.title'), t(status === 'blocked' ? 'sources.sealed.stopped' : 'sources.sealed.clean'));
  });
async function publish({ id, source }: SealedDelivery): Promise<void> {
  const sure = await dialog.confirm({
    title: t('delivery.confirm.title', { source: sourceName(source) }),
    message: t('delivery.confirm.text'),
    confirmText: t('delivery.publish'),
    cancelText: t('action.cancel'),
  }).result.catch(() => false);
  if (sure) await run(async () => { await api.publish(id, false); done(t('delivery.published.title'), t('delivery.published.text')); });
}

const speaksAgainst = ({ findings }: { findings: SealedDelivery['findings'] }) => findings.filter((f) => f.severity !== 'info').map(finding);
type State = 'good' | 'refused' | 'overdue' | 'none';
const stateOf = (s: SourceStatus): State => (!s.published ? 'none' : s.overdue ? 'overdue' : s.refused ? 'refused' : 'good');
const refusal = ({ source, refused }: SourceStatus): DeliveryDecision | undefined => (refused ? data.value!.decisions.find((d) => d.source === source.key && !d.published) : undefined);
</script>

<template>
  <div class="page">
    <div class="content">
      <h1>{{ t(waits ? 'sources.waiting' : 'sources.title') }}</h1>
      <CoarNotice v-if="error" variant="error" class="gap">{{ describe(error) }} <CoarButton size="xs" variant="ghost" @click="reload">{{ t('action.reload') }}</CoarButton></CoarNotice>
      <div v-else-if="!data" class="loading"><CoarSpinner size="l" :label="t('coar.ui.button.loading')" /></div>
      <template v-else>
        <div v-if="waits" class="waiting">
          <article v-for="d in data.deliveries" :key="d.id" class="panel">
            <CoarTag :variant="d.status === 'blocked' ? 'error' : 'success'">{{ t(d.status === 'blocked' ? 'sources.stopped' : 'sources.clean') }}</CoarTag>
            <h2>{{ sourceName(d.source) }}</h2>
            <p v-for="text in speaksAgainst(d)" :key="text">{{ text }}</p>
            <p v-if="!speaksAgainst(d).length">{{ t(isHistory(d.source) ? 'sources.cleanDays' : 'sources.cleanText', amounts(d)) }}</p>
            <div class="row">
              <CoarButton v-if="d.status === 'checked'" :disabled="busy" @click="publish(d)">{{ t('delivery.publish') }}</CoarButton>
              <CoarButton :variant="d.status === 'blocked' ? 'primary' : 'secondary'" icon-end="arrow-right" @click="router.push({ name: 'delivery', params: { id: d.id } })">{{ t(d.status === 'blocked' ? 'sources.check' : 'sources.look') }}</CoarButton>
            </div>
          </article>
          <article v-for="i in data.intake" :key="`intake-${i.id}`" class="panel">
            <CoarTag variant="info">{{ t(i.complete ? 'sources.arrived' : 'sources.arriving') }}</CoarTag>
            <h2>{{ sourceName(i.source) }}</h2>
            <p>{{ i.complete ? t(isHistory(i.source) ? 'sources.arrivedDays' : 'sources.arrivedText', { ...amounts(i), time: moment(i.retrievedAt) }) : t('sources.arrivingText') }}</p>
            <div v-if="i.complete" class="row"><CoarButton :loading="busy" @click="seal(i)">{{ t('sources.seal') }}</CoarButton></div>
          </article>
        </div>

        <h2 class="gap">{{ t('sources.valid') }}</h2>
        <ul class="list sources">
          <li v-for="s in data.sources" :key="s.source.key">
            <div><span class="place-name">{{ s.source.name }}</span><span class="muted">{{ t(s.source.kind === 'history' ? 'sources.days' : `sources.${s.source.kind}`) }}</span></div>
            <div v-if="s.published">
              <template v-if="s.source.kind === 'typical'"><span class="num">{{ t('sources.years', { years: years(s.published.release) }) }}</span><span class="muted small">{{ t('sources.fetched', { time: moment(s.published.retrievedAt) }) }}</span></template>
              <span v-else-if="s.source.kind === 'history'" class="num">{{ t('sources.fetched', { time: moment(s.published.retrievedAt) }) }}</span>
              <template v-else>
                <span class="num">{{ moment(s.published.issuedAt ?? s.published.retrievedAt) }}</span>
                <span v-if="s.published.nextExpectedAt" class="muted small">{{ t('sources.next', { time: moment(s.published.nextExpectedAt) }) }}</span>
              </template>
            </div>
            <div v-else />
            <div>
              <span v-if="s.published" class="num">{{ t(s.source.kind === 'forecast' ? 'sources.points' : 'sources.stations', { count: number(s.published.points) }) }}</span>
              <span class="muted small"><a :href="s.source.licenseUrl" target="_blank" rel="noopener">{{ s.source.license }}</a>, {{ t('sources.license', { day: fullDay(s.licenseCheckedOn) }) }}</span>
            </div>
            <CoarTag :variant="stateOf(s) === 'good' ? 'success' : stateOf(s) === 'none' ? 'neutral' : 'warning'">{{ t(`sources.state.${stateOf(s)}`) }}</CoarTag>
            <p v-if="refusal(s)" class="note">{{ t('sources.refused', { time: moment(refusal(s)!.at), why: speaksAgainst(refusal(s)!).join(' ') }) }}</p>
          </li>
        </ul>
        <p class="muted">{{ t('sources.rule') }}</p>

        <h2 class="gap">{{ t('sources.history') }}</h2>
        <ol v-if="data.decisions.length" class="list history">
          <li v-for="d in data.decisions" :key="d.id">
            <span class="muted num">{{ moment(d.at) }}</span>
            <span>
              <strong>{{ sourceName(d.source) }}</strong> {{ t(d.published ? 'sources.published' : 'sources.rejected') }}<template v-if="!d.published && speaksAgainst(d).length">: {{ speaksAgainst(d).join(' ') }}</template>
              <span v-if="d.note" class="muted small note">{{ d.note }}</span>
            </span>
            <span class="muted">{{ d.byService ? t('sources.automatic') : d.by }}</span>
          </li>
        </ol>
        <p v-else class="panel muted">{{ t('sources.nothing') }}</p>
      </template>
    </div>
  </div>
</template>

<style scoped>
.gap { margin: 48px 0 var(--coar-spacing-m); }
.loading { display: grid; place-items: center; min-height: 300px; }
.waiting { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(300px, 100%), 1fr)); gap: var(--coar-spacing-m); margin-top: var(--coar-spacing-l); }
article { display: grid; align-content: start; justify-items: start; gap: 8px; }
article h2 { margin-top: 6px; font-size: 25px; }
article p { max-width: 48ch; }
article .row { margin-top: 8px; }
.list { margin-bottom: var(--coar-spacing-m); padding: 0 var(--coar-spacing-l); border-radius: var(--coar-card-radius); background: var(--coar-background-neutral-primary); }
li + li { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.sources li { display: grid; grid-template-columns: minmax(0, 1.2fr) minmax(0, 1.2fr) minmax(0, 1.2fr) 150px; align-items: start; justify-items: start; gap: 6px 24px; padding: 18px 0; }
.sources li > div { display: grid; }
.sources .place-name { font-size: 19px; }
.sources a { color: inherit; }
.sources .note { grid-column: 2 / -1; max-width: 64ch; }
.history li { display: grid; grid-template-columns: 190px minmax(0, 1fr) auto; gap: 4px 24px; padding: 11px 0; }
.history .note { display: block; }
@container page (max-width: 900px) {
  .sources li { grid-template-columns: minmax(0, 1fr) auto; }
  .sources li > div { grid-column: 1; }
  .sources li > :nth-child(4) { grid-column: 2; grid-row: 1; }
  .sources .note { grid-column: 1 / -1; }
}
@container page (max-width: 720px) { .list { padding: 0 var(--coar-spacing-m); } .history li { grid-template-columns: minmax(0, 1fr) auto; } .history li > :nth-child(2) { grid-row: 1; grid-column: 1 / -1; } }
</style>

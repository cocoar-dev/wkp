<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNotice, CoarNumberInput, CoarSegmentedControl, CoarSelect, CoarSpinner, CoarTag, CoarTextInput } from '@cocoar/vue-ui';
import { computed, ref, shallowRef, watch } from 'vue';
import { api, type When } from '../api/client';
import type { Condition, EnterValue, EntryInfo, Field, NearbyValue } from '../api/contracts';
import { kilometres } from '../domain/circle';
import type { LookedAt } from '../domain/coordinates';
import { readable } from '../domain/names';
import { pointOf } from '../domain/origins';
import { DAY_FIELDS, kindOf, toShown, toStored } from '../domain/values';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { useLoad } from '../load';
import { may, sourceName } from '../session';
import { useOriginText } from './origin-text';

/** One value: what holds, where it is from, and for people who may edit it, another one. */
const props = defineProps<{ close: (changed?: boolean) => void; place: LookedAt; when: When; field: Field }>();

const { t, known, amount, number, day, moment } = useText();
const origins = useOriginText();
const { done, fail, describe } = useFeedback();

const ofDay = !!props.when.date;
const field = ref<Field>(props.field);
const { data, error, reload } = useLoad(() => api.value(props.place, field.value, props.when));

const kind = computed(() => kindOf(field.value, ofDay));
const say = (value: Parameters<typeof known>[2]) => known(field.value, ofDay, value);
const entry = computed(() => data.value?.entry);
const origin = computed(() => data.value?.measured ?? data.value?.forecast);
/** A grid has no station that an entry could belong to. */
const station = computed(() => (origin.value && origin.value.kind !== 'grid' ? { source: origin.value.source, id: pointOf(origin.value) } : null));

const editing = ref(false);
const tried = ref(false);
const busy = ref(false);
const value = ref<number | null>(null);
const condition = ref<Condition | null>(null);
const from = ref('');
const reason = ref('');
const reach = ref<'station' | 'radius'>('radius');
const radius = ref<number | null>(10);
/** Somebody's entry at the same place, which the user has not seen yet. */
const inTheWay = shallowRef<EntryInfo | null>(null);

watch(field, () => {
  data.value = null;
  void reload();
}, { immediate: true });
watch(data, (answer) => {
  if (!answer) return;
  value.value = condition.value = inTheWay.value = null;
  tried.value = false;
  reach.value = station.value ? 'station' : 'radius';
  // Where nothing is known, entering a value is all there is to do.
  editing.value = may('edit') && !answer.imported && !answer.entry;
});
watch([reach, radius], () => (inTheWay.value = null));

const errors = computed(() => {
  const limits = kind.value;
  const outside = limits && value.value !== null && (value.value < limits.min || value.value > limits.max);
  return {
    value: outside ? t('dialog.outside', { min: number(limits.min), max: number(limits.max), unit: limits.unit }) : limits && value.value === null ? t('dialog.missing.value') : '',
    condition: !limits && !condition.value ? t('dialog.missing.condition') : '',
    from: from.value.trim() ? '' : t('dialog.missing.from'),
    reason: reason.value.trim() ? '' : t('dialog.missing.why'),
    radius: reach.value === 'radius' && !(radius.value && radius.value >= 1 && radius.value <= 50) ? t('dialog.missing.radius') : '',
  };
});
const shown = (name: keyof typeof errors.value) => (tried.value || (name === 'value' && value.value !== null) ? errors.value[name] : '');
const far = computed(() => {
  const imported = data.value?.imported?.value;
  if (!kind.value || value.value === null || imported === undefined || errors.value.value) return '';
  return Math.abs(value.value - toShown(kind.value, imported)) >= kind.value.far ? t('dialog.far', { value: amount(kind.value, imported) }) : '';
});

function take({ value: near, origin: there }: NearbyValue): void {
  value.value = toShown(kind.value!, near);
  from.value = `${sourceName(there.source)}, ${readable(there.station)}`;
  editing.value = true;
}

/** The platform keeps one entry for each target. Whoever puts another in its place has to know it. */
async function entryThere(): Promise<EntryInfo | undefined> {
  const { entries } = await api.entries();
  const { month, date } = props.when;
  return entries.find(
    (e) => e.field === field.value && e.month === month && e.date === date
      && (reach.value === 'station' ? e.station?.source === station.value!.source && e.station.id === station.value!.id : !!e.radiusKm && kilometres(e, props.place) < 0.001),
  );
}

async function save(): Promise<void> {
  tried.value = true;
  if (busy.value || Object.values(errors.value).some(Boolean)) return;
  busy.value = true;
  try {
    const there = await entryThere();
    if (there && there.id !== entry.value?.id && there.id !== inTheWay.value?.id) {
      inTheWay.value = there;
      return;
    }
    const { lat, lon, elevation, name } = props.place;
    const body: EnterValue = {
      field: field.value,
      ...props.when,
      ...(kind.value ? { value: toStored(kind.value, value.value!) } : { condition: condition.value! }),
      ...(reach.value === 'station' ? { station: station.value! } : { lat, lon, elevation: elevation ?? undefined, radiusKm: radius.value! }),
      reason: reason.value.trim(),
      origin: from.value.trim(),
      place: name ?? undefined,
      replaces: there?.id,
    };
    await api.enter(body);
    done(t('dialog.saved.title'), t('dialog.saved.text'));
    props.close(true);
  } catch (problem) {
    fail(problem);
  } finally {
    busy.value = false;
  }
}

async function retract(): Promise<void> {
  busy.value = true;
  try {
    await api.retract(entry.value!.id);
    done(t('dialog.back.title'), t('dialog.back.text'));
    props.close(true);
  } catch (problem) {
    fail(problem);
  } finally {
    busy.value = false;
  }
}

const entered = (e: EntryInfo) => t(e.recordedBy ? 'dialog.entered' : 'dialog.enteredBy', { who: e.recordedBy ?? '', time: moment(e.recordedAt), origin: e.origin });
const earlier = (e: EntryInfo) => t(e.recordedBy ? 'dialog.pastBy' : 'dialog.past', { value: say(e), who: e.recordedBy ?? '', time: moment(e.recordedAt) });
const ended = (e: EntryInfo) => (e.retractedAt ? t(e.retractedBy ? 'dialog.retractedBy' : 'dialog.retracted', { who: e.retractedBy ?? '', time: moment(e.retractedAt) }) : t('dialog.expired'));

const fields = computed(() => DAY_FIELDS.map((name) => ({ value: name, label: t(`value.${name}`) })));
const conditions = computed(() => (['clear', 'partly_cloudy', 'cloudy', 'fog', 'rain', 'sleet', 'snow', 'thunderstorm'] as const).map((name) => ({ value: name, label: t(`condition.${name}`) })));
const reaches = computed(() => [
  { value: 'station', label: origin.value ? t('dialog.atStation', { name: origins.name(origin.value) }) : '' },
  { value: 'radius', label: t('dialog.around') },
]);
</script>

<template>
  <div class="value">
    <CoarFormField v-if="ofDay" :label="t('dialog.which')"><CoarSelect v-model="field" :options="fields" /></CoarFormField>
    <CoarNotice v-if="error" variant="error">{{ describe(error) }}</CoarNotice>
    <CoarSpinner v-else-if="!data" :label="t('coar.ui.button.loading')" />
    <template v-else>
      <div class="now">
        <strong class="num">{{ say(entry ?? data.imported) }}</strong>
        <CoarTag v-if="entry" variant="accent">{{ t('kind.hand') }}</CoarTag>
        <CoarTag v-else-if="origin && data.imported">{{ t(`kind.${origin.kind}`) }}</CoarTag>
      </div>
      <div v-if="entry" class="about">
        <p>{{ entry.reason }}</p>
        <p class="muted">
          {{ entered(entry) }} {{ entry.radiusKm ? t('dialog.radius', { radius: number(entry.radiusKm) }) : t('dialog.station') }}
          <template v-if="entry.date">{{ t('dialog.until', { day: day(entry.date) }) }}</template>
        </p>
        <p v-if="data.imported" class="muted">{{ t('dialog.says', { value: say(data.imported) }) }}</p>
      </div>
      <p v-else-if="origin && data.imported" class="muted about">{{ origins.name(origin) }}. {{ origins.line(origin) }}</p>
      <p v-else class="muted about">{{ t('dialog.noSource') }}</p>

      <section v-if="data.nearby.length">
        <h3>{{ t('dialog.nearby') }}</h3>
        <ul>
          <li v-for="near in data.nearby" :key="near.origin.source + near.origin.stationId">
            <span class="who">
              {{ readable(near.origin.station) }}
              <span class="muted small num">{{ near.origin.elevation === undefined ? `${number(near.origin.distanceKm)} km` : t('dialog.nearbyAt', { distance: number(near.origin.distanceKm), elevation: number(near.origin.elevation) }) }}</span>
            </span>
            <span class="num">{{ say(near) }}</span>
            <CoarButton v-if="may('edit')" size="xs" variant="ghost" :aria-label="`${t('dialog.take')}: ${readable(near.origin.station)}`" @click="take(near)">{{ t('dialog.take') }}</CoarButton>
          </li>
        </ul>
      </section>
      <section v-if="data.past.length">
        <h3>{{ t('dialog.before') }}</h3>
        <p v-for="old in data.past" :key="old.id" class="small">{{ earlier(old) }} <span class="muted">{{ ended(old) }}<template v-if="old.retractionNote"> {{ old.retractionNote }}</template></span></p>
      </section>

      <form v-if="editing" class="form" @submit.prevent="save">
        <CoarFormField v-if="kind" :label="t('dialog.value')" required :error="shown('value')" :warning="far"><CoarNumberInput v-model="value" :decimals="kind.digits" :suffix="kind.unit" /></CoarFormField>
        <CoarFormField v-else :label="t('dialog.value')" required :error="shown('condition')"><CoarSelect v-model="condition" :options="conditions" /></CoarFormField>
        <CoarFormField :label="t('dialog.from')" required :hint="t('dialog.fromHint')" :error="shown('from')"><CoarTextInput v-model="from" :maxlength="500" /></CoarFormField>
        <CoarFormField :label="t(entry || data.imported ? 'dialog.why' : 'dialog.whyNew')" required :error="shown('reason')"><CoarTextInput v-model="reason" :rows="2" :maxlength="500" /></CoarFormField>
        <div class="reach">
          <span class="label">{{ t('dialog.reach') }}</span>
          <CoarSegmentedControl v-if="station" v-model="reach" size="s" :aria-label="t('dialog.reach')" :options="reaches" />
          <label v-if="reach === 'radius'" for="value-radius" class="visually-hidden">{{ t('dialog.radiusLabel') }}</label>
          <CoarFormField v-if="reach === 'radius'" :error="shown('radius')"><CoarNumberInput id="value-radius" v-model="radius" :min="1" :max="50" :suffix="t('dialog.aroundKm')" /></CoarFormField>
        </div>
        <p v-if="when.date" class="muted small">{{ t('dialog.expires', { day: day(when.date) }) }}</p>
        <CoarNotice v-if="inTheWay" variant="warning" :label="t('dialog.replace.title')">{{ t('dialog.replace.text', { value: say(inTheWay), reason: inTheWay.reason }) }}</CoarNotice>
        <!-- Enter in a field sends the form. The buttons are in the footer, outside of it. -->
        <button type="submit" hidden />
      </form>
    </template>
    <CoarDialogFooter v-if="data && may('edit')">
      <template v-if="editing">
        <CoarButton variant="secondary" @click="close()">{{ t('action.cancel') }}</CoarButton>
        <CoarButton :loading="busy" @click="save">{{ t(inTheWay ? 'dialog.replace.action' : 'dialog.save') }}</CoarButton>
      </template>
      <template v-else>
        <CoarButton v-if="entry" variant="secondary" icon-start="undo-2" :loading="busy" @click="retract">{{ t('dialog.retract') }}</CoarButton>
        <CoarButton :variant="entry ? 'secondary' : 'primary'" icon-start="pencil" @click="editing = true">{{ t('dialog.change') }}</CoarButton>
      </template>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.value { display: grid; gap: var(--coar-spacing-m); color: var(--coar-text-neutral-primary); font: 16px/1.5 var(--coar-body-base-family); }
.now { display: flex; align-items: center; gap: 12px; }
.now strong { font-size: 34px; font-weight: 600; line-height: 1.1; }
.about { margin-top: -8px; }
h3 { margin-bottom: 4px; }
li { display: flex; align-items: center; gap: 12px; padding: 6px 0; border-top: 1px solid var(--coar-border-neutral-tertiary); }
.who { display: grid; flex: 1; line-height: 1.3; overflow-wrap: anywhere; }
.form { display: grid; gap: var(--coar-spacing-m); padding-top: var(--coar-spacing-m); border-top: 1px solid var(--coar-border-neutral-tertiary); }
.reach { display: grid; justify-items: start; gap: 8px; }
.label { font-size: 15px; font-weight: 600; }
</style>

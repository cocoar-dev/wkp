<script setup lang="ts">
import { CoarFormField, CoarIcon, CoarTextInput } from '@cocoar/vue-ui';
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef, useId, useTemplateRef, watch } from 'vue';
import { api } from '../api/client';
import type { PlacesAnswer } from '../api/contracts';
import { type LookedAt, readCoordinates } from '../domain/coordinates';
import { readable } from '../domain/names';
import { useFeedback } from '../feedback';
import { useText } from '../i18n';
import { usePlaceText } from './place-text';

/** Finds a place by its name, or takes coordinates. The select of the library only searches in options that it has already. */
const place = defineModel<LookedAt | null>({ required: true });
const props = withDefaults(defineProps<{ label: string; placeholder?: string; size?: 'm' | 'l'; clearable?: boolean }>(), { placeholder: undefined, size: 'l' });

const { t, number } = useText();
const { coordinates, title } = usePlaceText();
const { describe } = useFeedback();
const id = useId();
const root = useTemplateRef('root');

interface Choice extends LookedAt {
  icon: string;
  /** What it is, to tell namesakes apart. */
  about: string;
}
const text = ref('');
const open = ref(false);
const active = ref(0);
const answer = shallowRef<PlacesAnswer | null>(null);
const problem = ref('');

const typed = computed(() => readCoordinates(text.value));
const choices = computed<Choice[]>(() => {
  if (typed.value) return [{ ...typed.value, name: null, icon: 'compass', about: [t('place.coordinates'), metres(typed.value.elevation)].filter(Boolean).join(', ') }];
  return (answer.value?.places ?? []).map((found) => ({
    lat: found.lat,
    lon: found.lon,
    elevation: found.elevation ?? null,
    name: readable(found.name),
    icon: found.kind === 'place' ? 'map-pin' : 'compass',
    about: [found.detail ?? t(`place.kind.${found.kind}`), metres(found.elevation ?? null)].filter(Boolean).join(', '),
  }));
});
const metres = (elevation: number | null) => (elevation === null ? '' : `${number(elevation)} m`);
const message = computed(() => problem.value || (!typed.value && answer.value && !choices.value.length ? t('place.nothing') : ''));
const shown = computed(() => open.value && (choices.value.length > 0 || !!message.value));

function reset(): void {
  text.value = place.value ? title(place.value) : '';
  open.value = false;
  answer.value = null;
  problem.value = '';
}
watch(place, reset, { immediate: true });

let resting: ReturnType<typeof setTimeout> | undefined;
let asking: AbortController | undefined;
function type(value: string): void {
  text.value = value;
  clearTimeout(resting);
  asking?.abort();
  active.value = 0;
  problem.value = '';
  open.value = true;
  if (props.clearable && !value.trim()) {
    place.value = null;
    open.value = false;
    return;
  }
  if (typed.value || value.trim().length < 2) {
    answer.value = null;
    return;
  }
  resting = setTimeout(async () => {
    const mine = (asking = new AbortController());
    try {
      const found = await api.places(value.trim(), mine.signal);
      if (!mine.signal.aborted) answer.value = found;
    } catch (error) {
      if (!mine.signal.aborted) problem.value = describe(error);
    }
  }, 200);
}

function choose({ lat, lon, elevation, name }: Choice): void {
  place.value = { lat, lon, elevation, name };
  reset();
}

function press(event: KeyboardEvent): void {
  if (event.key === 'Escape' && open.value) {
    event.stopPropagation();
    return reset();
  }
  if (!shown.value || !choices.value.length) return;
  if (event.key === 'Enter') {
    event.preventDefault();
    choose(choices.value[active.value]!);
  } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
    event.preventDefault();
    const count = choices.value.length;
    active.value = (active.value + (event.key === 'ArrowDown' ? 1 : count - 1)) % count;
    void nextTick(() => root.value?.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' }));
  }
}

function leave(event: FocusEvent): void {
  if (!root.value?.contains(event.relatedTarget as Node | null)) {
    clearTimeout(resting);
    asking?.abort();
    reset();
  }
}

// The text input of the library has no way to pass these on to its field.
const field = () => root.value?.querySelector('input');
function announce(): void {
  const input = field();
  input?.setAttribute('aria-expanded', String(shown.value));
  if (shown.value && choices.value.length) input?.setAttribute('aria-activedescendant', `${id}-${active.value}`);
  else input?.removeAttribute('aria-activedescendant');
}
onMounted(() => {
  const input = field();
  input?.setAttribute('role', 'combobox');
  input?.setAttribute('aria-autocomplete', 'list');
  input?.setAttribute('aria-controls', `${id}-list`);
  announce();
});
watch([shown, active, choices], announce, { flush: 'post' });
onBeforeUnmount(() => {
  clearTimeout(resting);
  asking?.abort();
});
</script>

<template>
  <div ref="root" class="field" @focusin="($event.target as HTMLElement).tagName === 'INPUT' && ($event.target as HTMLInputElement).select()" @focusout="leave" @keydown="press">
    <CoarFormField :label="label" :hint="t('place.hint')">
      <CoarTextInput :model-value="text" :placeholder="placeholder ?? t('place.placeholder')" :size="size" :clearable="clearable" autocomplete="off" @update:model-value="type" />
    </CoarFormField>
    <div v-show="shown" class="found" @mousedown.prevent>
      <ul :id="`${id}-list`" role="listbox" :aria-label="t('place.results')">
        <li v-for="(choice, i) in choices" :id="`${id}-${i}`" :key="i" role="option" :aria-selected="i === active" @click="choose(choice)" @mousemove="active = i">
          <CoarIcon :name="choice.icon" size="s" />
          <span class="name">{{ choice.name ?? coordinates(choice) }}</span>
          <span class="muted small num">{{ choice.about }}</span>
        </li>
      </ul>
      <p v-if="message" class="muted small" role="status">{{ message }}</p>
      <p v-if="answer?.catalog === 'unavailable' && !typed" class="muted small">{{ t('place.noCatalog') }}</p>
    </div>
  </div>
</template>

<style scoped>
.field { position: relative; min-width: 0; }
.found { position: absolute; z-index: 10; top: calc(100% + 4px); left: 0; width: max(100%, min(420px, 90cqi)); max-height: 380px; overflow: auto; padding: 6px; border: 1px solid var(--coar-border-neutral-tertiary); border-radius: var(--coar-menu-radius); background: var(--coar-background-neutral-primary); box-shadow: var(--coar-shadow-l); }
li { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: 0 10px; align-items: center; padding: 8px 10px; border-radius: var(--coar-button-radius); cursor: pointer; }
li > .muted { grid-column: 2; }
li[aria-selected='true'] { background: var(--coar-background-neutral-tertiary); }
.name { font-weight: 550; overflow-wrap: anywhere; }
p { padding: 8px 10px; }
</style>

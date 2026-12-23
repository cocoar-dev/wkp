<script setup lang="ts">
import { CoarButton, CoarFormField, CoarNumberInput, CoarPopover } from '@cocoar/vue-ui';
import { ref, watch } from 'vue';
import { useText } from '../i18n';

/** Names have no elevation in every catalog, but in the mountains it decides which station counts. */
const elevation = defineModel<number | null>({ required: true });
const { t } = useText();
const draft = ref<number | null>(null);
const popover = ref(0);
watch(elevation, (value) => (draft.value = value), { immediate: true });

function apply(): void {
  elevation.value = draft.value;
  // A new popover is a closed one.
  popover.value++;
}
</script>

<template>
  <CoarPopover :key="popover" mode="click">
    <CoarButton variant="ghost" size="s" icon-start="mountain">{{ t(elevation === null ? 'place.elevationSet' : 'place.elevationChange') }}</CoarButton>
    <template #content>
      <form @submit.prevent="apply">
        <CoarFormField :label="t('place.elevation')"><CoarNumberInput v-model="draft" :min="-500" :max="9000" suffix="m" clamp-on-blur /></CoarFormField>
        <p class="muted small">{{ t('place.elevationHint') }}</p>
        <CoarButton type="submit" size="s">{{ t('place.elevationApply') }}</CoarButton>
      </form>
    </template>
  </CoarPopover>
</template>

<style scoped>
form { display: grid; justify-items: start; gap: 12px; width: 260px; padding: 16px; font: 15px/1.4 var(--coar-body-base-family); }
form > :first-child { width: 100%; }
</style>

<script setup lang="ts">
import type { LookedAt } from '../domain/coordinates';
import { useText } from '../i18n';
import ElevationField from './ElevationField.vue';
import { usePlaceText } from './place-text';

/** Where a place is and how high, below its name. */
defineProps<{ place: LookedAt; zone?: string }>();
const emit = defineEmits<{ change: [place: LookedAt] }>();
const { t, number } = useText();
const { coordinates } = usePlaceText();
</script>

<template>
  <div class="facts muted num">
    <span v-if="place.name">{{ coordinates(place) }}</span>
    <span>{{ place.elevation === null ? t('place.elevationUnknown') : `${number(place.elevation)} m` }}</span>
    <ElevationField :model-value="place.elevation" @update:model-value="emit('change', { ...place, elevation: $event })" />
    <span v-if="zone">{{ t('place.zone', { zone: zone.replaceAll('_', ' ') }) }}</span>
  </div>
</template>

<style scoped>
.facts { display: flex; flex-wrap: wrap; align-items: center; gap: 2px 16px; margin-top: 6px; }
</style>

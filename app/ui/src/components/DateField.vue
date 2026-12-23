<script setup lang="ts">
import { CoarFormField, CoarPlainDatePicker } from '@cocoar/vue-ui';
import { Temporal } from '@js-temporal/polyfill';
import { computed } from 'vue';

/** A date as the API writes it, such as 2026-12-24. */
const model = defineModel<string | null>({ required: true });
const props = defineProps<{ label: string; min: string }>();

const date = computed({
  get: () => (model.value ? Temporal.PlainDate.from(model.value) : null),
  set: (value) => (model.value = value?.toString() ?? null),
});
const first = computed(() => Temporal.PlainDate.from(props.min));
</script>

<template>
  <CoarFormField :label="label"><CoarPlainDatePicker v-model="date" :min="first" size="l" /></CoarFormField>
</template>

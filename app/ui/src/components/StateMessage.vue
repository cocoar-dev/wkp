<script setup lang="ts">
import { CoarIcon } from '@cocoar/vue-ui';

defineProps<{ icon: string; title: string; text?: string }>();
</script>

<template>
  <div class="message" role="status">
    <CoarIcon :name="icon" size="l" />
    <h2>{{ title }}</h2>
    <p v-if="text">{{ text }}</p>
    <div v-if="$slots.default" class="row"><slot /></div>
  </div>
</template>

<style scoped>
.message {
  display: grid;
  justify-items: center;
  gap: 8px;
  max-width: 400px;
  margin: 0 auto;
  padding: 32px 16px;
  color: var(--coar-text-neutral-secondary);
  text-align: center;
  text-wrap: balance;
}

h2 {
  color: var(--coar-text-neutral-primary);
}

.row {
  justify-content: center;
  margin-top: 8px;
}
</style>
